<h1 align="center">Mini Airways Voice Mod</h1>

<h4 align="center">
Adds Voice Control mode to the Mini Airways Mod branch, reusing core controls and UI from the official mode.
</h4>

<p align="center">
  <a href="#preview">English</a> ·
  <a href="#迷你空管语音控制">简体中文</a>
</p>

## Preview

| English |
| :---: |
| ![Voice Control Settings (English)](./media/voice-settings-en.png) |

## Installation

> Requires the Steam `mod_feat` branch of **Mini Airways** and **BepInEx 5**.

1. Download [MiniAirwaysVoiceMod-1.0.17.zip](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/download/v1.0.17/MiniAirwaysVoiceMod-1.0.17.zip) from [Releases](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/).
2. Exit the game, extract the archive, and merge the `BepInEx` folder into your game's root directory (keep your existing config, offline models, and other mods).
3. Launch the game and open **Settings → Voice Control** to choose a recognition mode:
   - **Offline (Default)**: No API key required. Select **SenseVoiceSmall** (recommended) or **Whisper Tiny**, then click **Download** next to **Model status**. Once downloaded, voice recognition works completely offline.
   - **Online**: Enter your model ID, API key, and endpoint URL, then use **Test latency** and **Test microphone** to verify your setup.

## Gameplay

- **Voice Control** is on the airport selection screen. If you have a mode selector, choose **Voice** first. Airports in China support Mandarin and English. Other airports in the built-in roster use English.
- The default **Push to Talk** key is **`F`**. You can change it in **Settings**. Hold the key, say one callsign and one instruction, then release. You can queue separate calls, issue commands while the clock is stopped or enable **Pause while talking**.
- **Callsigns** need the full flight number. If a second pass hears a different number, the aircraft keeps its previous instruction. Repeat the entire call. For VIP flights, read the name above the aircraft and leave out the bonus points.
  - **Standard mode** uses full callsigns, runway designators for takeoff and landing, and three-digit headings. Try “Southwest six six seven, fly heading one eight zero.”
  - **Lenient recognition** also accepts shorter phrases, a stand number or an aircraft color when it identifies just one aircraft.
- **Flight commands** cover takeoff and landing clearances, headings, direct routes to waypoints or exits, and status checks. Headings snap to the nearest 5° as they do with the mouse. If the Base Mod shows numbered corridor entrances, try “Southwest six six seven, enter corridor one.”
- **Realism in other modes** lets you use [Mini Realistic Airways](https://github.com/liamkrabs/MiniRealisticAirways2.0-Multilingual) in a voice game. Turn it on in **Options** before you start. Say “Southwest six six seven, climb” to go up one level. You can also descend, speed up, slow down or preset a heading or waypoint during the takeoff roll.
- Drag the grip on the left of the **voice bar** to move it. Its position is saved automatically. Double-click the grip to reset it.
- **Prevent cut-off speech** is on by default for new installations. While you can give commands, the microphone stays connected between calls. Offline recognition can include up to 240 ms of speech on either side of a key press. Online recognition sends only the audio recorded while you hold the key. To release the microphone between calls, turn off **Prevent cut-off speech** in **Settings → Voice Control**.

---

<h2 id="迷你空管语音控制">迷你空管语音控制</h2>

> 为《迷你空管》Mod 分支加入语音管制模式，操作逻辑及部分 UI 复用自正式版同名玩法。

### 预览

| 简体中文 |
| :---: |
| ![语音控制设置（简体中文）](./media/voice-settings-zh.png) |

### 安装

> 需要 Steam 版《迷你空管》的 `mod_feat` 分支和 **BepInEx 5**。

1. 前往 [Releases](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/) 下载 [MiniAirwaysVoiceMod-1.0.17.zip](https://github.com/liamkrabs/MiniAirwaysVoiceMod/releases/download/v1.0.17/MiniAirwaysVoiceMod-1.0.17.zip)。
2. 退出游戏，解压压缩包并将 `BepInEx` 文件夹合并到游戏根目录（保留现有配置、离线模型及其他 Mod）。
3. 启动游戏，打开 **设置 → 语音控制**，选择识别方式：
   - **离线识别（默认，免配置）**：无需任何密钥。选择 **SenseVoiceSmall**（推荐）或 **Whisper Tiny**，在 **模型状态** 一栏点击下载即可在本地离线使用。
   - **在线识别**：填写模型 ID、服务密钥与服务地址，并可通过 **响应速度测试** 和 **麦克风测试** 检查连通性与录音状态。

### 玩法介绍

- 在选图界面点击 **语音控制** 即可开局。有模式选择页时，先选 **语音**，再选机场。内置的国内机场支持中英文管制，海外机场使用英文。
- **按键通话** 默认使用 **`F`**，可以在设置中改键。按住说出一个呼号和一条指令，松开发送。连续发令时，每条单独按一次。暂停游戏时间后也能发令，还可以在设置里打开 **通话时暂停游戏**。
- **呼号** 要报全航班号。如果复听时听到的号码不同，飞机会保持原指令，请重新说一遍完整口令。VIP 航班按机顶显示的原名指挥，奖励分不用读。
  - **标准模式** 下，中文航班号逐位读，0、1、2、7 分别读作「洞、幺、两、拐」。起降时要报跑道号和许可，航向要读满三位。例如「南方拐拐洞洞，航向两拐洞」。
  - 打开 **宽松识别** 后，可以用更口语化的说法，也能用机位号或颜色点名，前提是只能对应一架飞机。
- **飞行指令** 支持许可起降、指定航向、直飞航点或离场点，以及查询航班状态。航向和鼠标拖动一样，按 5° 取整。基础 Mod 的走廊入口有编号时，可以说「上航四拐两五，进入一号走廊」。
- 联装 [真实空管](https://github.com/liamkrabs/MiniRealisticAirways2.0-Multilingual) 时，开局前在 **选项** 里打开 **在其他模式中启用拟真**。说「上航四拐两五，爬升」就能升一档。下降、加速、减速也一样，每次一档。滑跑时还可以预设离地后的航向或直飞航点。
- 拖动 **识别条** 左侧的三道竖纹，松手即可保存位置。双击竖纹恢复默认位置。
- **防止截音** 默认开启，升级时保留已有设置。可以发令时，松开按键后麦克风仍保持连接，系统可能一直显示占用。离线识别最多会补上按键前后各 240 毫秒的语音，在线识别只发送按住期间的声音。可在 **设置 → 语音控制** 中关闭。

---

**Components / 开源组件**: [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) · [GTCRN](https://github.com/Xiaobin-Rong/gtcrn) · [TinyPinyin.Net](https://github.com/hueifeng/TinyPinyin.Net)
