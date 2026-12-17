<h1 align="center">Mini Airways Voice Mod</h1>

<h4 align="center">
Adds Voice Control mode to the Mini Airways Mod branch, reusing core controls and UI from the official mode.
</h4>

<p align="center">
  <a href="#preview">English</a> ·
  <a href="#迷你空管语音控制">简体中文</a>
</p>

## Preview

| English | 简体中文 |
| :---: | :---: |
| ![Voice Control Settings (English)](./media/voice-settings-en.png) | ![语音控制设置（简体中文）](./media/voice-settings-zh.png) |

## Installation

> Requires the Steam Mod branch of **Mini Airways** with **BepInEx 5** installed.

1. Download the latest release from the [Releases](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/) page.
2. Exit the game, extract the archive, and merge the `BepInEx` folder into your game's root directory (keep your existing config, offline models, and other mods).
3. Launch the game and open **Settings → Voice Control** to choose a recognition mode:
   - **Offline (Default)**: No API key required. Select **SenseVoiceSmall** (recommended) or **Whisper Tiny**, then click **Download** next to **Model status**. Once downloaded, voice recognition works completely offline.
   - **Online**: Enter your model ID, API key, and endpoint URL, then use **Test latency** and **Test microphone** to verify your setup.

## Gameplay

- **Push to Talk**: Hold **`F`** (rebindable in settings) to speak and release to issue commands. Multiple commands can be queued sequentially, and you can continue issuing commands while the game is paused.
- **Core Commands**: Clear aircraft for takeoff and landing, assign headings or turns, direct flights to waypoints or departure exits, and query current aircraft status.
- **Airport Radio Languages**: Airports in China support both Mandarin and English; international airports use English only.
- **Standard & Beginner Modes**:
  - **Standard Mode**: Follows real-world ICAO/CAAC/FAA radio phraseology with full callsigns, clearances, runways, and three-digit headings.
  - **Beginner Mode**: Supports natural phrasing, parking stand numbers, or aircraft colors.
- **Launching Voice Mode**: Click **Voice Control** on the airport selection screen (or pick **Voice** if your mode menu provides a mode selector).

---

<h2 id="迷你空管语音控制">迷你空管语音控制</h2>

> 为《迷你空管》Mod 分支加入语音管制模式，操作逻辑及部分 UI 复用自正式版同名玩法。需要 **BepInEx 5**。

### 预览

| 简体中文 | English |
| :---: | :---: |
| ![语音控制设置（简体中文）](./media/voice-settings-zh.png) | ![Voice Control Settings (English)](./media/voice-settings-en.png) |

### 安装

1. 前往 [Releases](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/) 页面下载最新版 Mod。
2. 退出游戏，解压压缩包并将 `BepInEx` 文件夹合并到游戏根目录（保留现有配置、离线模型及其他 Mod）。
3. 启动游戏，打开 **设置 → 语音控制**，选择识别方式：
   - **离线识别（默认，免配置）**：无需任何密钥。选择 **SenseVoiceSmall**（推荐）或 **Whisper Tiny**，在 **模型状态** 一栏点击下载即可在本地离线使用。
   - **在线识别**：填写模型 ID、服务密钥与服务地址，并可通过 **响应速度测试** 和 **麦克风测试** 检查连通性与录音状态。

### 玩法介绍

- **按键通话**：默认按住 **`F`** 键说话、松开发送指令（可在设置中改键）；支持连续发令排队，手动暂停游戏时也可继续下达指令。
- **支持指令**：涵盖许可起飞、许可降落、指定航向/左右转、直飞航点、飞往离场目的地以及查询航班状态。
- **机场通话语言**：国内机场支持中英文双语管制，海外机场使用英文管制。
- **双模式兼容**：
  - **标准模式**：贴合民航陆空通话规范，需使用完整航司呼号、标准许可短语及精确跑道/航向。
  - **宽松模式**：支持口语化表达，也可用机位号或颜色点名飞机。
- **进入语音模式**：在选图界面点击 **语音控制** 即可开局（若游戏入口带有模式切换卡片，选择 **语音** 即可）。

---

**Components / 开源组件**: [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) · [GTCRN](https://github.com/Xiaobin-Rong/gtcrn) · [TinyPinyin.Net](https://github.com/hueifeng/TinyPinyin.Net)
