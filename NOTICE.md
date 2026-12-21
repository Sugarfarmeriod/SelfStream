# 依赖与许可

本仓库提供项目源码，未附加新的开源授权。请保留各文件已有的版权与许可声明。

- 服务端使用 aiohttp（Apache-2.0）和 cryptography（Apache-2.0 或 BSD-3-Clause，生成本地开发证书时使用）。依赖由安装环境获取。
- 主播端在运行时调用 OBS Studio / libobs（GPL-2.0-or-later）及独立 FFmpeg 进程（具体许可依构建选项而定）。分发链接 libobs 的程序前应核对 GPL 对整体程序、源代码和声明的要求。
- Windows、.NET Framework、系统字体及硬件驱动由用户环境提供。未包含字体、表情位图、外部程序、库或其安装包。
