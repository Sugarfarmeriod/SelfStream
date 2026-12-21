# SelfStream 部署指南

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

## 从零配置与验证

### 1. 服务端环境

在专用账号的全新项目目录内执行以下命令。开发试运行与正式房间使用两个独立目录，二者不要共用邀请、证书或状态。

```sh
umask 077
python3 -m venv .venv
. .venv/bin/activate
python -m pip install -r requirements.txt
python setup_room.py
```

把实际证书链和私钥放到前述位置。以下示例保持回环监听，正式连接前将示例源替换为受信任的实际 HTTPS 源，并把 BIND 设为该服务器的私有 IPv4 地址。

```sh
export PUBLIC_ORIGIN=https://example.invalid:8443
export BIND=127.0.0.1
export PORT=8443
python server.py
```

PUBLIC_ORIGIN 只含协议、主机名及必要的端口，不带路径、查询或尾斜线。浏览器和主播端都需要验证该主机名对应的证书。SSH 返回的服务器 LAN 地址必须能在同一端口接受 TLS 连接。可选的 RELAY_ORIGIN 需使用单独的可信 HTTPS 源。配置它不会自动创建中继。反向代理要保留 Origin、查询参数和 WebSocket 升级请求，允许长连接并禁用媒体缓存。仅开放必要入口，拒绝从公网直接访问文件目录。

### 2. 主播端配置

安装上述依赖并在 Windows 用户环境中配置 SELFSTREAM_FFMPEG。先通过已核验的 SSH 别名确认服务器可用。以下命令在项目根目录运行，仅检查文件是否就位，不输出邀请或票据。把示例别名改成自己的别名。

```powershell
ssh -o BatchMode=yes -o StrictHostKeyChecking=yes stream-server "test -r selfstream-portable/invite && test -r selfstream-portable/ticket.py && command -v python3"
Test-Path -LiteralPath $env:SELFSTREAM_FFMPEG -PathType Leaf
$profileDir = Join-Path $env:LOCALAPPDATA 'SelfStreamPortable'
New-Item -ItemType Directory -Force -Path $profileDir | Out-Null
$config = Join-Path $profileDir 'connection.json'
if (-not (Test-Path $config)) { Copy-Item ./connection.example.json $config }
notepad.exe $config
```

编辑后保存并关闭。确认 origin 和服务端 PUBLIC_ORIGIN 完全相同，alias 对应已验证的 SSH 主机。然后执行以下命令。

```powershell
./studio/build.ps1
./studio/SelfStream.exe
```

### 3. 第一次试播

1. 用无私人内容的测试窗口，确认来源、预览、画质、声音来源和麦克风状态。应用音频可能包含同一浏览器的其他标签，整屏采集可能包含系统通知。
2. 等主播身份验证通过，复制观看链接并手动开始直播。用独立浏览器打开邀请，确认首帧、声音、提问和回复。必要时点击开启声音。
3. 分别看原画和高清，观察连接栏与播放器缓冲。再用独立外网复核，记录所选画质、起播等待、卡顿次数和音画同步。测试结束后在主播端停止直播。
4. 分享截图或日志前先删除完整链接、身份信息、地址和令牌。不要把房间配置、诊断报告和本地密钥提交到版本库。

## 常见问题

| 现象 | 优先检查 |
| --- | --- |
| 页面能开，提示邀请无效 | 使用完整邀请，包括井号后的内容。仅打开页面地址不能进房。 |
| 主播无法连接 | 检查 SSH 主机密钥、别名、私网 IPv4、时钟、证书链和监听端口。只用浏览器能打开网页无法证明 LAN 直推可用。 |
| 无画面或没有高清选项 | 核对 OBS 版本、AMF 编码支持、FFmpeg 路径和副流启动情况。浏览器需要 Web Crypto、MSE 和 H.264 / AAC 支持。 |
| 视频有画面但没有人声 | 先确认浏览器未静音，再看主播麦克风勾选、输入设备、增益和电平。播放设备声音与麦克风是两路独立输入。 |
| 悬浮窗口只在页内显示 | 独立互动窗口依赖 Document Picture-in-Picture。缺少支持时可在页内切换聊天位置。 |
| 反复缓冲 | 对比独立公网和局域网，分别排查源端编码负载、服务出口、分片迟到和浏览器掉帧。报告按房间限频，密文保存在服务端。 |

[返回首页](../README.md) · [依赖与许可](../NOTICE.md)
