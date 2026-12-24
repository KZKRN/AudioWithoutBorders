using System.Net.NetworkInformation;
namespace AWB;

internal static class Discovery
{
    const int Port=46171;
    static readonly IPAddress Group=IPAddress.Parse("239.255.46.17");
    public static IPAddress[] Addresses()=>NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter=>adapter.OperationalStatus==OperationalStatus.Up && adapter.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
        .SelectMany(adapter=>adapter.GetIPProperties().UnicastAddresses)
        .Select(entry=>entry.Address).Where(ip=>ip.AddressFamily==AddressFamily.InterNetwork).ToArray();

    public static async Task Announce(string pin,CancellationToken stop)
    {
        var data=Encoding.UTF8.GetBytes($"AWB1|{pin}|{Environment.MachineName}");
        while(!stop.IsCancellationRequested)
        {
            foreach(var address in Addresses())
            {
                try
                {
                    using var socket=new UdpClient(new IPEndPoint(address,0));
                    socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,address.GetAddressBytes());
                    socket.Send(data,new IPEndPoint(Group,Port));
                }
                catch(SocketException){}
            }
            await Task.Delay(1500,stop);
        }
    }
    public static async Task Listen(Action<string,string,string> found,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var client=new UdpClient();
                client.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
                client.Client.Bind(new IPEndPoint(IPAddress.Any,Port));
                foreach(var ip in Addresses())
                    try {client.JoinMulticastGroup(Group,ip);}catch(SocketException){}
                using var timer=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timer.CancelAfter(15000);
                while(true)
                {
                    var message=await client.ReceiveAsync(timer.Token);
                    var fields=Encoding.UTF8.GetString(message.Buffer).Split('|');
                    if(fields is ["AWB1",{Length:20},{Length:<=64}])
                        found(fields[1],fields[2],message.RemoteEndPoint.Address.ToString());
                }
            }
            catch(OperationCanceledException){}
            catch(SocketException){await Task.Delay(2000,stop);}
        }
    }
}
