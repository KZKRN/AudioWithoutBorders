# 实现与验证边界

- Desktop.cs、Main.xaml 使用 WPF 事件处理与独立音频、网络状态对象，200 ms 刷新仪表，未采用完整 MVVM。配置和房间证书用当前 Windows 用户 DPAPI 保护。自动连接只在上次会话活跃时触发。音量与静音仅在当前房间进程内记忆。
- Discovery.cs 每 1.5 秒在活动 IPv4 接口公告名称与公开证书摘要，列表可保留过期记录。连接备选为手填 IP。设备发现本身不提供身份认证。
- Link.cs 使用 .NET SslStream 与 Windows Schannel。密钥由证书 SHA-256 摘要前 15 字节与随机 12 字节房间口令分别 Base64 编码拼接。客户端固定证书指纹，口令只在 TLS 内提交。主机每次返回新随机 256 位流密钥和 4 字节流号。应用自行定义分帧，密码算法均调用系统库。UDP 使用 AesGcm，12 字节 nonce 由流号和递增的 64 位小端包序组成，960 字节 PCM，16 字节标签。序号窗口排重。心跳约 1 秒，超时约 6 秒，重试等待 2 秒。共享密钥授权持有者加入，主动断开不永久封禁。
- Audio.cs 使用 NAudio 3.4 WasapiRecorder 共享回环、系统格式转换、事件驱动、MMCSS Audio。回环不支持该库的最短周期模式。发送端池化数据块，8 包满时丢最旧，网络发送在采集回调外执行。每 750 ms 复查端点。WasapiPlayer 请求 IAudioClient3，无法使用时回退共享模式。主机不开采集。
- Mixer.cs 每路 32 槽，48 kHz 双声道，每包 240 帧，PCM16 净载约 1.536 Mbit/s。按序读取，缺包先淡出再补零，积压超阈值跳到近期包。目标 2–10 包，按欠载和稳定期调整。根据队列深度微调线性插值步长，最大偏差约 0.2%。非阻塞取包，Float32 逐路增益后硬限幅，多路满幅可能产生失真。静音不停止消费。
- 目标 30–50 ms，实际取决于捕获周期、分包、网络、缓冲、渲染及耳机。未实现声学端到端自动测量。

## 参考与许可

对照 [NAudio](https://github.com/naudio/NAudio) 的 WasapiPlayer 共享模式初始化和低周期格式限制，使用 MIT 包。NOTICE.txt 随附 NAudio 与 .NET 声明。xUnit 和 WiX 仅用于测试及构建。

对照 [SonoBus](https://github.com/sonosaurus/sonobus) 的 SonobusPluginProcessor 缓冲时间和延迟测量区分（GPL），[Scream](https://github.com/duncanthrax/scream) Unix 接收器的 recvfrom 与目标、最大延迟区分（仓库 Microsoft 许可），[VBAN](https://vb-audio.com/Voicemeeter/vban.htm) 公开 PCM 规格及 [SysVAD](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample/) WaveRT 流实现。未引入这些项目代码、专有协议或驱动。

## 验证范围

测试覆盖双路本机 TLS 和加密 UDP、重连、独立增益、静音恢复、限幅、丢包与缓冲边界。加速的双路一小时数据模拟不代表实际运行一小时。真实端到端延迟需要在目标网络和耳机上测量。
