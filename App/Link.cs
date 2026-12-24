global using System.Net;
global using System.Net.Sockets;
global using System.Security.Cryptography;
global using System.Security.Cryptography.X509Certificates;
global using System.Text;
using System.Net.Security;
using System.Collections.Concurrent;

namespace AWB;

internal static class Pair
{
    public static X509Certificate2 Create()
    {
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN=AWB",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var created=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10));
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx,""),"",X509KeyStorageFlags.UserKeySet|X509KeyStorageFlags.Exportable);
    }
    public static string Pin(X509Certificate certificate) =>
        Convert.ToBase64String(certificate.GetCertHash(HashAlgorithmName.SHA256),0,15);
    public static string Code(X509Certificate certificate)=>Pin(certificate)+Convert.ToBase64String(RandomNumberGenerator.GetBytes(12));
}

internal sealed class Sender : IDisposable
{
    readonly UdpClient socket=new();
    readonly AesGcm aes;
    readonly byte[] packet=new byte[988];
    long sequence;
    public Sender(IPAddress address,byte[] config)
    {
        socket.Connect(address,Room.Port);
        aes=new(config.AsSpan(4),16);
        config.AsSpan(0,4).CopyTo(packet);
    }
    public void Send(ReadOnlySpan<byte> audio)
    {
        BitConverter.TryWriteBytes(packet.AsSpan(4),++sequence);
        aes.Encrypt(packet.AsSpan(0,12),audio,packet.AsSpan(12,960),packet.AsSpan(972));
        socket.Send(packet);
    }
    public void Dispose(){aes.Dispose();socket.Dispose();}
}

internal sealed class Room
{
    public const int Port=46170;
    public readonly Mixer Mix=new();
    readonly ConcurrentDictionary<int,(Track Track,AesGcm Cipher)> peers=new();
    readonly ConcurrentDictionary<string,Gain> levels=new();
    int serial;
    public volatile string Status="准备中", Network="";
    public volatile int Rtt=-1;
    public long Sent;
    public volatile bool Retry=true;
    public volatile string Address="";
    public volatile int Baseline=3;

    public async Task Host(X509Certificate2 cert,string code,CancellationToken stop,bool local=false)
    {
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var bind=local?IPAddress.Loopback:IPAddress.Any;
        using var server=new TcpListener(bind,Port);
        server.Start();
        using var udp=new UdpClient(new IPEndPoint(bind,Port));
        var token=scope.Token;
        var reader=Receive(udp,token);
        var beacon=local?Task.CompletedTask:Discovery.Announce(code[..20],token);
        Status="房间已开启";
        try
        {
            while(true)
            {
                var accept=server.AcceptTcpClientAsync(token).AsTask();
                if(await Task.WhenAny(reader,accept)==reader) await reader;
                var client=await accept;
                _=Accept(client,cert,code,token);
            }
        }
        finally {scope.Cancel();await Task.WhenAll(reader,beacon).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
    }

    async Task Receive(UdpClient udp,CancellationToken stop)
    {
        var packet=new byte[1400];
        var plain=new byte[960];
        while(!stop.IsCancellationRequested)
        {
            try
            {
                int length=(await udp.Client.ReceiveFromAsync(packet,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),stop)).ReceivedBytes;
                if(length!=988 || !peers.TryGetValue(BitConverter.ToInt32(packet),out var peer)) continue;
                lock(peer.Cipher)
                    peer.Cipher.Decrypt(packet.AsSpan(0,12),packet.AsSpan(12,960),packet.AsSpan(972,16),plain);
                peer.Track.Push(BitConverter.ToInt64(packet,4),plain);
            }
            catch(CryptographicException){Network="音频包认证失败";}
            catch(ObjectDisposedException){}
            catch(SocketException error){Network=error.Message;await Task.Delay(20,stop);}
        }
    }
    void Refresh(){lock(peers) Mix.Inputs=peers.Values.Select(entry=>entry.Track).ToArray();}

    async Task Accept(TcpClient client,X509Certificate2 cert,string code,CancellationToken token)
    {
        using var connection=client;
        using var life=CancellationTokenSource.CreateLinkedTokenSource(token);
        var stop=life.Token;
        life.CancelAfter(8000);
        int id=Interlocked.Increment(ref serial);
        try
        {
            client.NoDelay=true;
            using var tls=new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions{ServerCertificate=cert},stop);
            var hello=new byte[80];
            await tls.ReadExactlyAsync(hello,stop);
            if(!CryptographicOperations.FixedTimeEquals(hello.AsSpan(0,16),Encoding.ASCII.GetBytes(code[20..]))) return;
            string name=Encoding.UTF8.GetString(hello,16,64).TrimEnd('\0');
            byte[] config=RandomNumberGenerator.GetBytes(36);
            BitConverter.TryWriteBytes(config.AsSpan(),id);
            Track track;
            lock(peers)
            {
                var level=levels.GetOrAdd(name,_=>new Gain());
                if(peers.Values.Any(peer=>peer.Track.Gain==level)) level=new Gain();
                track=new Track(name,level,Baseline,life);
                peers[id]=(track,new AesGcm(config.AsSpan(4),16));
            }
            Refresh();
            await tls.WriteAsync(config,stop);
            var ping=new byte[4];
            while(true)
            {
                life.CancelAfter(6000);
                if(track.Dismissed)
                {
                    await tls.WriteAsync(BitConverter.GetBytes(int.MinValue),stop);
                    return;
                }
                long start=Stopwatch.GetTimestamp();
                await tls.WriteAsync(ping,stop);
                await tls.ReadExactlyAsync(ping,stop);
                track.Rtt=(int)Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                BitConverter.TryWriteBytes(ping.AsSpan(),track.Rtt);
                await Task.Delay(1000,stop);
            }
        }
        catch(System.Security.Authentication.AuthenticationException error){Network=error.GetBaseException().Message;}
        catch(Exception error) when(error is IOException or OperationCanceledException or SocketException or ObjectDisposedException){}
        catch(Exception error){Network=error.Message;}
        finally
        {
            if(peers.TryRemove(id,out var peer)) lock(peer.Cipher) peer.Cipher.Dispose();
            Refresh();
        }
    }

    public async Task Join(string code,string name,Func<Sender,CancellationToken,Task> capture,CancellationToken stop)
    {
        do
        {
            using var session=CancellationTokenSource.CreateLinkedTokenSource(stop);
            var token=session.Token;
            session.CancelAfter(8000);
            try
            {
                Status="正在连接 "+Address;
                var ip=IPAddress.Parse(Address);
                using var client=new TcpClient{NoDelay=true};
                await client.ConnectAsync(ip,Port,token);
                using var tls=new SslStream(client.GetStream(),false,(_,cert,_,_)=>cert!=null && Pair.Pin(cert)==code[..20]);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions{TargetHost="AWB",AllowTlsResume=false},token);
                var hello=new byte[80];
                Encoding.ASCII.GetBytes(code.AsSpan(20),hello);
                Encoding.UTF8.GetBytes(name,hello.AsSpan(16));
                await tls.WriteAsync(hello,token);
                var config=new byte[36];
                await tls.ReadExactlyAsync(config,token);
                using var sender=new Sender(ip,config);
                Status="已连接 "+ip;
                Network="";
                var producer=capture(sender,token);
                try
                {
                    var ping=new byte[4];
                    while(true)
                    {
                        session.CancelAfter(6000);
                        await tls.ReadExactlyAsync(ping,token);
                        if(BitConverter.ToInt32(ping)==int.MinValue)
                        {
                            Network="主机已手动断开此设备";
                            Retry=false;
                            return;
                        }
                        await tls.WriteAsync(ping,token);
                        Rtt=BitConverter.ToInt32(ping);
                        if(producer.IsCompleted) {await producer;break;}
                    }
                }
                finally{session.Cancel();await producer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
            }
            catch(Exception error) when(!stop.IsCancellationRequested)
            {
                Network=error is EndOfStreamException or System.Security.Authentication.AuthenticationException?"连接关闭，请检查配对码":error.Message;
            }
            Rtt=-1;
            Status=Retry?"连接中断，正在重试":"已断开";
            if(Retry) await Task.Delay(2000,stop);
        }while(Retry && !stop.IsCancellationRequested);
    }
}
