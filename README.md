# CC1352 串口 Bootloader 烧录工具

通过 CH340X 的 RTS/DTR 自动复位 CC1352P 并进入 ROM 串口 Bootloader，实现类似 TI Flash Programmer 2 的烧录、擦除、MAC、CCFG 管理。

## 硬件连接

| CH340X | CC1352P | 说明 |
|---|---|---|
| TXD | RX（ROM BSL 默认 DIO12） | |
| RXD | TX（ROM BSL 默认 DIO13） | |
| RTS# | nRESET | 低有效复位 |
| DTR#（第 6 脚） | DIO15 | BL 后门，低有效 |
| GND | GND | |

> ⚠ **CH340X 第 6 脚默认是 TNOW**（RS-485 方向控制），必须在该脚外接 **约 4.7 kΩ 下拉电阻到 GND**，上电后才会工作在 DTR# 模式。
> 另外请确认 CH340X 的 IO 电平是 3.3 V（V3/VCC 接法），不要用 5 V 驱动 CC1352。

固件 `ccfg.c`（SysConfig → Device Configuration → Bootloader）需配置：

```
BOOTLOADER_ENABLE = 0xC5   // 启用 ROM Bootloader
BL_ENABLE         = 0xC5   // 启用引脚后门
BL_PIN_NUMBER     = 15     // DIO15
BL_LEVEL          = 0      // 低电平有效
```

空片（或 CCFG 被擦除）时芯片上电会自动进入 Bootloader，无需后门。

## 图形界面

`src/CC1352Flasher` —— 运行 `CC1352Flasher.exe`。

- **程序烧录**：HEX/BIN（可拖放），擦除方式（仅镜像页 / 全部页 / 整片 / 不擦除），保留页，保留次 MAC，BL 配置防锁死，CRC32 校验，完成后复位运行。未连接时点击“开始烧录”会自动复位进入 BSL。每次烧录都会重新读取文件，适合“编译 → 烧录”循环。
- **IEEE 次地址（量产，烧录页下方）**：烧录时同时写入次 IEEE。两种来源：
  - 指定地址，成功后自动加 N；
  - Excel (.xlsx) / CSV / TXT 列表依次取用（自动识别地址列；已用地址记录在 `列表文件.progress.csv`，不会重复分配）。
  可选“芯片已有次地址时保留原地址”（升级场景不消耗新地址）。每次烧录结果追加到程序目录 `burn_log.csv`（时间、结果、ChipID、主 IEEE、本次次 IEEE、固件）。
  点击底部“本次 IEEE”可跳转修改。
- **MAC 地址**：读取出厂主地址（FCFG1）；读写 CCFG 次地址（IEEE 8 字节 / BLE 6 字节）；写入后自动加 1（批量生产）。
- **CCFG 配置**：全部字段与解码；修改 BL 后门引脚/电平。
- **存储器**：读取任意区域到 BIN/HEX、十六进制查看、CRC32、按页擦除、整片擦除。
- **设置**：引脚映射/反相、后门引脚、时序、超时、通信 HEX 跟踪、手动引脚测试。

设置自动保存到程序目录的 `settings.json`。

## 命令行

`src/CC1352Flasher.Cli`（`cc1352cli.exe`），适合产线脚本：

```
cc1352cli info    -p COM12
cc1352cli program -p COM12 app.hex --erase image --fix-bl
cc1352cli program -p COM12 -b 460800 app.hex --set-ieee 00:12:4B:00:00:00:00:01
cc1352cli mac     -p COM12 --ieee 00:12:4B:00:11:22:33:44 --ble 80:6F:B0:11:22:33
cc1352cli read    -p COM12 0x0 0x58000 backup.bin
cc1352cli erase   -p COM12 --bank
cc1352cli reset   -p COM12
```

通用选项：`-b 波特率`、`--no-entry`（不用 DTR/RTS）、`--stay`（结束后不复位）、`--trace`（打印收发数据）。

## 构建

需要 .NET 9 SDK。

```
dotnet build CC1352Flasher.sln -c Release
# 单文件发布（目标机需安装 .NET 9 桌面运行时）
dotnet publish src/CC1352Flasher -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
# 免安装运行时（体积较大）
dotnet publish src/CC1352Flasher -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish-sc
```

## GitHub 自动构建与发布

`.github/workflows/build.yml`：

| 触发 | 动作 |
|---|---|
| 推送到 main / PR | 编译 + 自检（`tests/CC1352Flasher.SelfTest`），产物在 Actions 页面下载 |
| 推送标签 `v*`（如 `v1.1.0`） | 以上 + 自动创建 Release，附两个安装包 |

- `CC1352Flasher-v1.1.0-win-x64.zip`：标准版（约 1 MB，需安装 [.NET 9 桌面运行时](https://dotnet.microsoft.com/download/dotnet/9.0)）
- `CC1352Flasher-v1.1.0-win-x64-standalone.zip`：独立版（约 48 MB，免安装运行时）

发布新版本：

```
git tag v1.1.0
git push origin v1.1.0
```

标签带 `-`（如 `v1.1.0-beta`）会标记为预发布，不会推送给自动更新。

## 在线更新

CI 构建时会把仓库名（owner/repo）写入程序。软件启动时（每 6 小时最多一次）查询 GitHub 最新 Release，
有新版本时标题栏出现提示，可一键下载 → 自动替换 → 重启（`settings.json`、`burn_log.csv` 等保留）。
也可在“设置 → 软件更新”中手动检查、关闭自动检查，或填写其他仓库。

- 仓库需为 **Public**，私有仓库无法匿名获取 Release。
- 程序放在无写权限的目录（如 Program Files）时会改为打开发布页手动下载。
- 本地编译的版本未写入仓库名，默认不检查更新。

## 安全机制

- 拒绝写入会禁用 ROM Bootloader 的 CCFG（`BOOTLOADER_ENABLE != 0xC5`）。
- 镜像后门引脚与硬件设置不一致时提示或自动修正。
- CCFG 改写：目标字为空白则直接编程；否则备份整页 → 擦除 → 回写 → CRC 校验 → 读回比对。
- 通信超时或取消后自动断开，下次操作重新同步。

协议实现参考 `REFERENCE/`（TI SWRA466 sblAppEx）。详细设计见 [PLAN.md](PLAN.md)。
