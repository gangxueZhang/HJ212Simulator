# HJ 212 现场机模拟器

一个用于 HJ 212 协议联调的桌面模拟器。它在不连接真实数采仪的情况下模拟现场机（数采仪）与上位机之间的 TCP 通信，帮助验证上位机对报文的编码、解码、CRC、加密、分包以及请求应答流程的处理能力。支持 HJ/T 212—2005、HJ 212—2017、HJ 212—2025 三版协议的核心通信能力。

![image-20261210172924050](_assets/images/README/image-20261210172924050.png)

## 主要功能

- TCP 客户端模式（主动连接、自动重连）与 TCP 服务端模式（监听端口、接受多个连接）。
- 手工构造报文：标准 CP 模板、点位/信息字段插入、原始线路帧编辑、发送前预览。
- 三版协议版本切换、Flag 版本位校验、命令能力矩阵与编解码字典查阅。
- 9011/9012/9013/9014 交互、历史数据召测、自动分包、定时发送与 9015 心跳。
- HJ 212—2025 的 SM4-ECB/NoPadding 数据区加密、Hex 文本密文与 1014 密钥更新。
- 报文级与时序级故障注入（如 CRC 错误、半包、丢包），用于容错测试。
- 报文解析、协议收发日志、程序诊断日志。
- 用户配置 JSON 持久化，浅色/深色主题（可跟随系统）。

> 注意：本程序是**现场机模拟器**，不是完整上位机或采集平台；“支持三版协议”指已实现的核心通信与联调能力，不代表三版标准中的所有行业业务命令均已实现真实设备语义。

## 技术栈

| 层次 | 选型 |
| --- | --- |
| 语言与运行时 | C# 12 / .NET 8 |
| UI | Avalonia 11.2.1（Fluent 主题、DataGrid），MVVM |
| 网络 | `System.Net.Sockets` / `NetworkStream` / `Channel` |
| 加密 | BouncyCastle.Cryptography（纯托管 SM4） |
| 配置与日志 | `System.Text.Json`，自研协议日志与诊断日志 |
| 测试 | xUnit + FluentAssertions |

项目采用分层架构：`Domain`（协议规则）→ `Application`（会话与用例编排）→ `Infrastructure`（TCP、编解码、加密、持久化）→ `Presentation.Avalonia`（界面），`Bootstrapper` 为可执行入口。依赖方向由外向内，领域层不依赖 UI、网络或第三方加密库。

## 快速开始

### 环境要求

- .NET 8 SDK
- 任意支持 Avalonia 的桌面系统（Windows 为主验证平台；macOS / Linux 需图形环境）

### 构建与运行

```bash
# 还原依赖
dotnet restore HJ212Simulator.sln

# 编译（Release）
dotnet build HJ212Simulator.sln -c Release

# 运行单元测试（288 项）
dotnet test HJ212Simulator.sln

# 启动应用
dotnet run --project src/HJ212.Bootstrapper/HJ212.Bootstrapper.csproj
```

应用默认端口为 **8000**，可在界面中修改。配置优先保存在程序目录的 `settings.json`；目录不可写时回退到系统用户数据目录（Windows 为 `%LOCALAPPDATA%\HJ212Simulator\settings.json`）。

### 打包与部署

打包遵循平台原生原则：**Windows 包仅在 Windows 构建，macOS 包仅在 macOS 构建，deb 包仅在 Debian/Ubuntu 等对应 Linux 环境构建**。三个打包脚本均已加入操作系统硬校验，在其他系统会直接报错退出；不要由一个系统统一打包所有平台的部署包。

**Windows（Windows x64，Git Bash）**

```bash
bash build/windows/build-exe.sh
# 产物：publish/win-x64/HJ212Simulator.exe
#       publish/installer/HJ212Simulator-setup-1.0.0.exe（安装 Inno Setup 6 后生成）
```

**macOS（默认 Apple Silicon；Intel Mac 将 RID 改为 osx-x64）**

```bash
VERSION=1.0.0 RID=osx-arm64 bash build/macos/build-dmg.sh
# 产物：publish/HJ212Simulator-osx-arm64-1.0.0.dmg（另有 .app 与 .zip）
```

**Debian / Ubuntu（x86_64）**

```bash
VERSION=1.0.0 ARCH=amd64 RID=linux-x64 bash build/linux/build-deb.sh
# 产物：publish/hj212simulator_1.0.0_amd64.deb
```

完整的构建环境要求、产物说明、产物路径和部署方式，详见 **[打包与部署说明](docs/打包与部署说明.md)**。

## 目录结构

```text
HJ212Simulator/
├── src/
│   ├── HJ212.Domain/                  # 报文模型、CRC、命令矩阵、CP 模板、字典、交互状态
│   ├── HJ212.Application/             # 会话、分发、分包、定时任务、密钥与配置模型
│   ├── HJ212.Infrastructure/          # TCP、编解码、SM4、流分帧、日志、JSON 存储
│   ├── HJ212.Presentation.Avalonia/   # 界面与 ViewModel
│   └── HJ212.Bootstrapper/            # 程序入口与进程级异常处理
├── tests/                             # Domain / Application / Infrastructure 单元测试
├── build/                             # Windows / macOS / Linux 打包脚本
├── docs/                              # 使用说明书、详细设计、三版国家标准 PDF
└── HJ212Simulator.sln
```

## 文档

- [使用说明书](docs/HJ212现场机模拟器使用说明书.md) —— 界面、连接、报文构造、加密、故障注入与常见问题。
- [详细设计](docs/HJ212现场机模拟器详细设计.md) —— 架构、领域模型、应用层流程、基础设施与测试设计。
- [通用协议模拟器开发流程](docs/通用协议模拟器开发流程.md) —— 协议模拟器类项目的通用开发方法与检查清单。
- [打包与部署说明](docs/打包与部署说明.md) —— 分平台的构建与部署流程。
- `docs/中华人民共和国国家生态环境标准HJ212-2005.pdf`、`...HJ212-2017.pdf`、`...HJ212-2025.pdf` —— 协议标准原文，报文细节以标准为准。
