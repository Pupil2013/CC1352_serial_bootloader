# CC1352P 串口 Bootloader 下载工具 —— 实现计划

## 已确定的需求与硬件

| 项 | 取值 |
|---|---|
| 开发语言 | C# / .NET 9 WinForms（另附命令行工具，便于产线脚本与自测） |
| USB 转串口 | CH340X |
| RESET | CH340X **RTS#** → CC1352P nRESET（无三极管，直连） |
| BOOT | CH340X **DTR#** → CC1352P **DIO15**（无三极管，直连），**低电平有效** |
| 目标芯片 | CC1352P（352 KB Flash，页 8 KB，CCFG 位于 0x57FA8） |
| 默认串口 | COM12 |

CH340 的 DTR#/RTS# 为低有效输出：`DtrEnable/RtsEnable = true` → 引脚输出低电平。
因此：RESET 拉低 = `RTS = true`；DIO15 拉低（进入 BSL）= `DTR = true`。软件中支持改映射与反相。

## 协议要点（移植自 TI sblAppEx / SblDeviceCC2652）

- 帧：`[len][checksum][cmd][data…]`，len = 数据长 + 3，checksum = (cmd + Σdata) & 0xFF；多字节参数大端。
- 应答：`00 CC` = ACK，`00 33` = NAK；设备回数据包 `[len][chk][data]` 后主机需回 ACK。
- 自动波特率：发送 `55 55` 等待 ACK。
- 命令：PING 0x20 / DOWNLOAD 0x21 / GET_STATUS 0x23 / SEND_DATA 0x24 / RESET 0x25 / SECTOR_ERASE 0x26 /
  CRC32 0x27 / GET_CHIP_ID 0x28 / MEMORY_READ 0x2A / MEMORY_WRITE 0x2B / BANK_ERASE 0x2C / SET_CCFG 0x2D。
- 状态：0x40 SUCCESS / 0x41 UNKNOWN_CMD / 0x42 INVALID_CMD / 0x43 INVALID_ADR / 0x44 FLASH_FAIL。
- 单包最多 252 字节数据；内存读最多 253 字节或 63 字。
- Flash 大小 = `[0x4003002C] & 0xFF` × 8 KB；RAM 由 `[0x40082250] & 3` 决定。
- CCFG（末页尾部 0x58 字节）：IEEE_MAC_0/1 @+0x20/+0x24，IEEE_BLE_0/1 @+0x28/+0x2C，BL_CONFIG @+0x30。
  BL_CONFIG：[31:24] BOOTLOADER_ENABLE（0xC5 启用），[16] BL_LEVEL，[15:8] BL_PIN_NUMBER，[7:0] BL_ENABLE（0xC5 启用后门）。
  DIO15 低有效的值为 **0xC5FE0FC5**。
- 主 MAC（出厂，只读）：FCFG1 MAC_BLE_0/1 @0x500012E8/EC，MAC_15_4_0/1 @0x500012F0/F4。

## 进入 / 退出 Bootloader 时序

1. 打开串口时两线均为“释放”（高电平），避免误复位。
2. DIO15 拉低 → RESET 拉低 20 ms → 释放 RESET → 保持 DIO15 低 100 ms（ROM 采样后门引脚）。
3. 发送 `55 55` 自动波特率 → PING → 释放 DIO15。
4. 复位运行：DIO15 释放（高）→ RESET 脉冲 → 应用启动。

**前提**：芯片为空片（CCFG 无效时 ROM 自动进入 BSL），或固件 `ccfg.c` 中配置
`BOOTLOADER_ENABLE=0xC5, BL_ENABLE=0xC5, BL_PIN_NUMBER=15, BL_LEVEL=0`。工具会在烧录前检查并可自动修正。

## 软件架构

```
src/
├─ CC1352Flasher.Core      协议与业务（无 UI 依赖）
│   ├─ SblTransport        串口、帧收发、ACK/NAK、DTR/RTS
│   ├─ Cc13x2Bsl           所有 BSL 命令（擦除/写入/读取/CRC/CCFG）
│   ├─ DeviceSession       连接生命周期、引脚时序、读取器件信息
│   ├─ FirmwareImage       Intel HEX / BIN 解析与导出（稀疏镜像）
│   ├─ Ccfg / DeviceInfo   CCFG 字段解码、型号推断、MAC 工具
│   └─ FlashOps            擦除+保留+编程+校验、CCFG 安全改写
├─ CC1352Flasher           WinForms 界面
└─ CC1352Flasher.Cli       命令行（info / program / erase / read / mac / reset）
```

## 功能清单

1. 连接：串口枚举（显示 CH340 友好名）、波特率、自动 DTR/RTS 进入 BSL、复位运行、断开。
2. 器件信息：Chip ID、型号推断（CC1352P 等）、版本、封装、Flash/RAM、主/次 MAC、BL 配置、镜像有效性。
3. 程序烧录：HEX/BIN（拖放），擦除方式（仅镜像页 / 全部页 / 整片 / 不擦除），
   保留页范围、保留 CCFG 次 MAC、BL 配置防锁死自动修正、CRC32 校验、完成后复位运行。
4. MAC 地址：读取主地址；读写 CCFG 次地址（IEEE 8 字节、BLE 6 字节）；恢复默认；写入后自动加 1（批量生产）。
5. CCFG：全部字段列表与解码；BL 后门编辑（使能/引脚/电平）。改写采用“备份整页→擦除→回写→校验”，
   若目标字仍为 0xFFFFFFFF 则直接编程无需擦页。禁止写入会禁用 ROM Bootloader 的配置。
6. 存储器工具：读取任意区域到 BIN/HEX、十六进制查看、按页擦除、整片擦除、CRC32。
7. 设置：引脚映射/反相、BL 引脚与电平、时序参数、应答超时、通信 HEX 跟踪、手动引脚测试；设置自动保存。

## 里程碑

| 阶段 | 内容 | 验证 |
|---|---|---|
| M1 | 工程骨架、串口枚举、DTR/RTS 手动控制 | 引脚电平测量 |
| M2 | 进入 BSL 时序、自动波特率、PING、Chip ID | CLI `info` 稳定连上 |
| M3 | 内存读、Flash/RAM、主 MAC、CCFG 解析 | 与 Flash Programmer 2 读数一致 |
| M4 | HEX/BIN 解析、擦除、编程、CRC 校验、防锁死 | 烧录例程能运行并可再次进入 BSL |
| M5 | 保留页、保留 MAC、写次 MAC、CCFG 编辑 | 前后比对 |
| M6 | 界面完善、设置持久化、批量 MAC、打包 | 回归测试 |

## 进度（2026-12-07）

- M1–M6 代码已全部完成：Core / WinForms 界面 / CLI，Release 构建无警告，`publish/` 下为单文件版。
- 离线自测通过：HEX/BIN 解析与导出、0xFF 跳过、保留页切分、BL_CONFIG 编码 (0xC5FE0FC5)、MAC 字节序、CRC32。
- 硬件联调：COM12 上 RTS→RESET 工作正常（每次脉冲后应用均重启）；
  但 DTR 无论高低芯片都进入应用，自动波特率无 ACK → **尚未进入 BSL**。待排查：
  1. CH340X 第 6 脚是否已加 4.7 kΩ 下拉（否则为 TNOW，DTR 不起作用）；
  2. 当前固件 ccfg.c 是否启用了 DIO15 低电平后门。
  进入 BSL 后需验证：info / 读 CCFG / 烧录 / 校验 / MAC 写入。

## 硬件验证结果（2026-12-07，COM12，CC1352P QFN7x7 352KB）

- 自动进入 BSL（RTS→RESET，DTR→DIO15 低）正常；先前失败的原因是旧固件 CCFG 禁用了 Bootloader。
- 读取信息、整片备份（115200：36 s）、烧录（460800：352 KB 镜像 7.3 s，跳过 FF 后实际 142.6 KB）、CRC 校验通过。
- 次 IEEE 写入：直接改写 CCFG 页、烧录时合入镜像、烧录后单独改写三种路径均通过；恢复后整片 CRC 与备份一致 (0xE9C057F0)。
- 新增：烧录页“IEEE 次地址（量产）”——手动/自动递增、Excel/CSV 列表、保留已有地址、burn_log.csv 追溯。
