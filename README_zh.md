<h1 align="center">Project Elysia</h1>

<p align="center">
  <a href="./README.md">English</a> | <b>简体中文</b>
</p>

<div align="center">
  <video src="https://github.com/user-attachments/assets/98d98c72-10f7-4f97-b188-faf507eff20f" width="80%" autoplay loop muted playsinline>
  </video>
</div>

一个基于 Unity + Python 的实时 3D AI 虚拟陪伴引擎：支持语音/文字双输入，由大语言模型驱动人设、表情、动作、**长期记忆**与**可偷看的内心独白**，并通过本地 `GPT-SoVITS` 实时流式克隆语音与口型同步回应你。

---

## 项目简介

Project Elysia 将 3D AI 角色的 **「大脑」**、**「记忆」**、**「声音」** 与 **「身体」** 串联为低延迟实时管线：

- **大脑（LLM）：** 接入任意 OpenAI 兼容接口，基于结构化 JSON 角色设定卡，每轮同步输出 `dialogue`（台词）、`expression`（表情）、`gesture`（动作）以及 `internal_thought_in_character`（角色内心独白）。
- **记忆系统（Stage 1 Memory）：** 按用户与角色隔离的持久化记忆系统（`memory_manager.py` + `memory_store.py`），支持对话滑动窗口、现实时间间隔感知、熟悉度阶段演进、情绪余韵延续，以及后台异步提炼「用户事实」与「角色第一人称回忆」。
- **听觉与声音（STT + 流式 TTS）：** 本地 GPU 加速的 **`faster-whisper`** 语音识别 + 本地 **`GPT-SoVITS`**（`api_v2.py`）实时流式 PCM 语音合成。
- **身体与交互 UI（Unity）：** 基于 `UniVRM` + `uLipSync` + `TextMesh Pro`，内置长达 60 秒的环形缓冲区长录音、7 柱实时声波反馈、可折叠历史记录、文字输入与全局语音静音模式、右上角「偷看内心独白」气泡，以及 Android 竖屏自适应布局。

## 核心工程亮点

- **端到端流式语音协议：** 后端通过 `tts_stream_start` / `tts_stream_chunk` / `tts_stream_end` 分块推送带采样率元数据的 PCM 音频，Unity 在语音尚未全部生成完时即可边收边播并驱动口型同步。
- **环形缓冲区长录音防截断：** Unity 端采用 10 秒循环 Ring Buffer 分段抽取累加 16kHz 单声道 PCM（最长支持 60 秒），配合 16 MiB WebSocket 帧上限与空转录拦截，解决长时间开麦识别为空的问题。
- **全链路延迟观测：** 内置 `TurnTimer` 与单次请求追踪 ID（`[req_xxxxxxxx]`），逐阶段记录 `decode / stt / llm / tts_ttfb / tts_stream / end_to_end` 真实耗时。
- **生产就绪基础（Phase 0）：** 提供 `GET /health` 与 `GET /ready` 健康检查、可选 `ELYSIA_AUTH_TOKEN` WebSocket 鉴权（Bearer Header / `?token=`）、GPU 并发排队保护（`server_busy` 过载保护）、请求级独立临时 WAV 清理，以及 Unity 客户端 `wss://` 指数退避自动重连（`2s -> 15s`）。
- **配置驱动音色热切换：** 所有 TTS 预设、参考音频与权重路径集中在 `Backend/core/config.py`，切换音色无需重启后端服务。

## 技术栈

| 层级 | 技术选型 |
| --- | --- |
| 前端 / 3D 渲染 | Unity 2022.3+ (C#)、UniVRM (VRM)、uLipSync、TextMesh Pro |
| 后端 / 编排 | Python 3.9+、`asyncio`、`websockets` |
| 大语言模型 (LLM) | OpenAI 兼容接口（可自由配置 Base URL / 模型） |
| 语音转文字 (STT) | `faster-whisper`（CUDA GPU 加速） |
| 文字转语音 (TTS) | GPT-SoVITS（`api_v2.py` 本地 HTTP 服务），流式 PCM |
| 记忆存储 | 本地 JSON 持久化存储（`Backend/data/memory/`，默认不入库） |
| 配置与密钥 | `.env` + `Backend/core/config.py` |
| 后续规划部署 | `Three.js + @pixiv/three-vrm` 网页端、Docker Compose、Nginx、Cloudflare Tunnel |

## 工作流程

1. Unity 客户端录制语音（16kHz 单声道 PCM）或接收文本输入，经由 WebSocket（支持 `ws://` / `wss://` 与 Bearer Token 鉴权）发送至后端。
2. `elysia_server.py` 通过 `TurnQueueGuard` 控制 GPU 并发排队，并交由 `SpeechRecognizer`（`faster-whisper`）在独立临时 WAV 文件上完成转录。
3. `LLMHandler` 将角色设定卡（`.json`）、现实时间/熟悉度上下文与历史长期记忆注入 Prompt，解析模型返回的结构化 JSON。
4. `TTSHandler` 调用本地 `GPT-SoVITS` 流式返回 PCM 音频块；Unity 端同步展示台词、更新历史记录、切换 3D 表情动作、驱动口型，并可在右上角点开「内心独白」。
5. 回复完成后，`MemoryManager` 在后台静默保存本轮对话并提炼新的长期记忆与情绪余韵。

## 快速开始

### 环境准备

- **Python 3.9+**（建议使用虚拟环境）
- **Unity Editor 2022.3+**（如需打包手机 APK 请勾选 Android Build Support）
- **NVIDIA 显卡**（已配置 CUDA / cuDNN，用于本地运行 `faster-whisper` 与 `GPT-SoVITS`）
- 一个 **OpenAI 兼容的 LLM API Key 与 Base URL**（支持 Gemini 兼容接口、OpenAI、DeepSeek 或本地 Ollama/vLLM 等）
- 本地运行中的 **`GPT-SoVITS`**（`api_v2.py`）服务，以及你自己准备的声音模型权重与参考音频

### 安装与配置

1. 克隆本仓库：
   ```sh
   git clone https://github.com/Yau0608/Project-Elysia.git
   cd Project-Elysia
   ```
2. 创建 Python 虚拟环境并安装依赖：
   ```sh
   python -m venv Backend/.venv
   .\Backend\.venv\Scripts\activate
   pip install -r Backend/requirements.txt
   ```
3. 复制 `.env.example` 为 `.env`，填入 `OPENAI_COMPAT_API_KEY`、`OPENAI_COMPAT_BASE_URL`、`OPENAI_COMPAT_MODEL`（如需公网访问可额外配置 `ELYSIA_AUTH_TOKEN`）。
4. 检查 `Backend/core/config.py` 中的 `TTS_ACTIVE_VOICE` 与 `TTS_VOICE_PRESETS`，指向你本地的 GPT-SoVITS 权重与 3–10 秒参考音频。
5. 用 Unity 打开 `Frontend/` 目录，直接加载 **`Assets/Scenes/DemoVRMScene.unity`** —— 该场景已预配置好仓库内置的无版权示范模型 `DemoAvatar.vrm` 与全套最新聊天/声波 UI，克隆下来即可直接试跑！

> **关于角色模型与语音权重（自带模型 / Bring Your Own Avatar）：**
> 出于版权合规考虑，本仓库**不包含**任何第三方商业 IP 的 3D 模型（如米哈游 / 崩坏：星穹铁道模型）或训练好的 GPT-SoVITS 语音权重。你可以先用 `DemoVRMScene.unity`（`DemoAvatar.vrm`）跑通全流程，再自由替换成你自己喜欢的 `.vrm` 模型与本地声线权重。（`CyreneScene.unity` 仅为作者本地开发场景占位。）

### 本地运行

1. 启动本地 `GPT-SoVITS`（`api_v2.py`）服务。
2. 启动 Elysia 后端服务：
   ```sh
   python Backend/core/elysia_server.py
   ```
   *（随时可通过 `GET http://localhost:8765/health` 与 `/ready` 检查服务状态。）*
3. 在 Unity 中打开 `DemoVRMScene.unity` 并点击 **Play**。
4. 点击右下角麦克风开麦聊天（带 7 柱声波动画），或在左侧输入框打字 / 切换静音纯文字模式，点击右上角气泡即可偷看她的内心小剧场！

### 运行后端单元测试

```powershell
$env:PYTHONPATH = "Backend"
python -m unittest discover -s Backend/tests -v
```

## 生产部署蓝图

如果你计划将项目部署到个人服务器（例如树莓派作为公网入口网关 + 家用显卡主机作为私有推理节点，配合 Cloudflare Tunnel 免费穿透），可参考 [docs/deployment-blueprint.md](docs/deployment-blueprint.md)。

## 后续开发路线（Roadmap）

**角色体验与交互**

- [x] **Stage 1 持久化记忆系统：** 滑动窗口、熟悉度演进、情绪余韵与后台自动提炼用户事实/角色第一人称回忆。
- [x] **聊天历史、文字输入与移动端适配：** 可折叠历史面板、静音纯字模式、7 柱声波反馈、中文字体动态回退、Android 竖屏安全区适配。
- [ ] **思考延迟优化（6s -> ~2.5s）：** LLM 流式输出首句台词即并行送入 GPT-SoVITS 合成，大幅缩短首字开口等待时间。
- [ ] **丰富动作与微表情库：** 更多 3D 肢体动作与基于浮点权重的自然微表情过渡。

**平台与部署**

- [x] **Phase 0 生产就绪加固：** `/health` & `/ready` 探针、`wss://` + Bearer 鉴权、GPU 排队限流（`server_busy`）、请求 ID 追踪与断线自动重连。
- [ ] **轻量级网页端（`Three.js + @pixiv/three-vrm`）：** 无需安装 APK，浏览器打开即聊，并计划支持本地拖拽加载任意 `.vrm` 模型。
- [ ] **容器化与网关/算力分离：** Docker Compose + Nginx + Cloudflare Tunnel，将公网入口与本地 GPU 推理节点解耦。

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
*(本项目 100% 为个人学习与兴趣驱动的非商业开源项目，不包含也不分发任何第三方受版权保护的角色模型与声音权重。)*
