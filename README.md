# SelfStream

私人直播源码。Windows 主播端通过 OBS 库采集，FFmpeg 封装媒体，浏览器通过 HTTPS 和 WebSocket 观看并聊天。支持局域网直推、分路补片和手选画质。无预置房间、账号、证书、媒体或编译产物。

## 本机试运行

在新的项目根目录用 Python 3.12 创建并激活虚拟环境，执行

```sh
python -m pip install -r requirements.txt
python setup_room.py --local-tls
python server.py
```

浏览器打开 https://localhost:8443/private 可检查页面。未提供邀请时不能进房。开发证书仅供 localhost 使用，有效期七天，请勿安装为受信任根。脚本仅在新目录初始化，生成独立随机邀请和主播签名密钥。不要在运行中的房间重复初始化。

## 部署自己的房间

1. 使用独立的 POSIX 服务账号，在其主目录下的 selfstream-portable 目录放置服务端文件。使用同一账号在该目录安装依赖并运行 python setup_room.py（不带开发证书参数）。限制目录访问权限。
2. 放入自己的有效 TLS 证书链 cert/fullchain.pem 和私钥 cert/privkey.pem。设置环境变量 PUBLIC_ORIGIN 为实际 HTTPS 源，例如 https://example.invalid:8443（无尾斜线）。BIND 默认为回环地址，部署时指定服务的局域网接口。PORT 默认 8443，须和主播直连端口及公开源一致。可选 RELAY_ORIGIN 只额外允许受信任的观众来源，中继须自行配置。
3. 从该目录运行 python server.py。确保主播通过局域网 IPv4 可访问服务，观众可通过受信 HTTPS 访问。反代需支持 WebSocket 升级和长连接。不要公开服务目录、SSH 管理端或本地 RTMP。主播与服务端时钟应同步。
4. Windows x64 主播机需 .NET Framework 4.8、OBS Studio 33.x（含 AMD AMF、AAC、WASAPI 和捕获模块）、支持 H.264 AMF 的显卡和 Windows OpenSSH。设置环境变量 SELFSTREAM_FFMPEG 指向本机支持 RTMP 监听与分片 MP4 的 ffmpeg.exe。无需导入个人 OBS 场景。
5. 自行配置 OpenSSH 主机别名，使用已核验主机密钥、非交互认证和上述专用账号。别名仅含字母、数字、短横线、下划线，以字母或数字开头。客户端读取远端邀请、调用 python3 selfstream-portable/ticket.py 并用 SSH 会话确定局域网源和目标地址。服务端需提供 python3。请勿提交 SSH 配置或密钥。
6. 将 connection.example.json 复制到 Windows 本地应用数据目录下的 SelfStreamPortable 子目录，命名为 connection.json（UTF-8 无 BOM）。填入相同的 PUBLIC_ORIGIN 和自己的别名。在 PowerShell 运行 ./studio/build.ps1，双击 studio 下生成的 SelfStream.exe。选择来源并预览，检查音源后手动开播。点击“复制观看链接”，仅通过可信渠道给受邀者。浏览器可能需要点按启用声音。

## 隐私与维护

邀请的片段包含解密材料，任何持有完整链接的人均可观看。客户端首次取用时生成本机 DPAPI 保护的密钥，请保留相同 Windows 用户及其本地应用数据。丢失后旧消息可能无法恢复。服务端保存密文、连接元数据和时间信息，网页代码由服务端提供，需信任网页来源。多人共用同一邀请会共享部分房间状态。

运行数据仅留在本地，包括 invite、host.key、cert、state、连接配置和生成的二进制文件。升级时先停用自己的测试实例并备份数据，避免覆盖这些文件。仓库不包含已配置的公网入口、托管中继、旧版迁移脚本或历史数据。表情使用系统字形，显示效果依设备而异。
