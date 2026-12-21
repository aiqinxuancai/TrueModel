<div align="center">

# TrueModel

**纯 C# 的模型检测与归因管理平台**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![SQLite](https://img.shields.io/badge/SQLite-本地持久化-003B57)
![Docker](https://img.shields.io/badge/Docker-支持-2496ED)

多站点 · 多 Key · 定时检测 · 指纹归因 · 结果通知

</div>

## 项目来源

本项目的模型归因方法、挑战提示词和默认指纹库源自 **[xqy2006/ModelTrace](https://github.com/xqy2006/ModelTrace)**，感谢原作者的研究与开源贡献。

参考版本：[09a0ae5](https://github.com/xqy2006/ModelTrace/tree/09a0ae5009d943aa6cb5dd3c914b83b7e70826ac)（Absolute-Dominance v6 指纹算法）。TrueModel 将检测流程移植为 C#，**运行和发布均不依赖 Python**；v6 推理与上游 Python/NumPy 实现逐候选对照，概率偏差小于 1e-9。移植部分与指纹库保留上游 MIT 许可，详见 [来源与许可](THIRD-PARTY-NOTICES.md)。

## 页面截图

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png" />
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/overview.png" />
  <img alt="检测总览" src="docs/screenshots/overview.png" />
</picture>

<p align="center"><sub>检测总览工作台，支持浅色 / 深色主题切换（<a href="docs/screenshots/overview.png">浅色模式</a> · <a href="docs/screenshots/overview-dark.png">深色模式</a>）</sub></p>

| 检测详情（归因 / Juice / 糖果） | 丹顶鹤骑行 · 上下文类型选择 |
| :---: | :---: |
| ![检测详情](docs/screenshots/detection-detail.png) | ![丹顶鹤骑行上下文类型选择](docs/screenshots/crane-riding-picker.png) |

| 丹顶鹤骑行 · SVG 历史与大图预览 | 站点配置（多协议分层管理） |
| :---: | :---: |
| ![丹顶鹤骑行历史预览](docs/screenshots/crane-riding.png) | ![站点配置](docs/screenshots/configuration.png) |

| 指纹库与 HLWY 基准 | 检测设置 |
| :---: | :---: |
| ![指纹库与 HLWY 基准](docs/screenshots/banks.png) | ![检测设置](docs/screenshots/settings.png) |

## 功能

内置默认指纹库为 ModelTrace 提交 `09a0ae5009d943aa6cb5dd3c914b83b7e70826ac` 的 v6 统一库，包含 GPT 与 Claude 两个家族共 22 个模型（较旧版新增 gpt-6.1-sol、gpt-6.1-terra、gpt-6.2-astra、gpt-6.2-sol、claude-haiku-5-5、claude-sonnet-5-5）。已有默认库可在指纹库页面点击“从上游更新默认库”，下载校验成功后保留 ID 原位更新。启动时若数据库缺少默认库，会添加内置版本；若现有默认库仍是 v6 之前的旧格式，启动时自动原位替换为内置 v6 库（保留 ID，已排队的检测仍使用提交时的旧库快照），已是 v6 的默认库不会被覆盖。

- **分层管理**：站点 → 多个 API Key → 多个模型，密钥加密存储。在站点配置中点击 Key 名称旁的铅笔图标可重命名 Key（1–200 个字符），密钥本身不变，历史记录保留检测时的名称。
- **多协议支持（OpenAI / Claude / Gemini）**：支持 OpenAI / Codex（优先模拟 Codex CLI 调用 `/v1/responses`，附带 `codex_cli_rs` User-Agent、`originator`、`OpenAI-Beta: responses=experimental`、`session_id` / `conversation_id`、`instructions`、`store: false`、`input` 消息块并默认流式 SSE 且兼容 JSON 返回；端点不支持时自动回退至 `/v1/chat/completions`，并保留 Codex 请求头）、Claude / Claude Code（模拟 Claude Code CLI 调用 `/v1/messages?beta=true`，附带 `claude-cli/... (external, cli)` User-Agent、`x-app: cli`、`anthropic-version`、`anthropic-beta`、`anthropic-dangerous-direct-browser-access`、`x-stainless-*`、`system` 身份块、`metadata.user_id`、`messages` 文本块并默认流式 SSE 且兼容 JSON 返回）和 Google Gemini（`/v1beta/models/{model}:generateContent` / `:streamGenerateContent?alt=sse`）三种原生接口协议，并默认提供自动探测。可在站点配置指定站点默认协议，也可按单个模型或批量覆盖模型协议（同一多协议中转站下可为 GPT、Claude、Gemini 分别指定原生协议）。模型自动获取同样兼容 OpenAI（附带 Codex 请求头）、Anthropic（附带 Claude Code 请求头、`x-api-key` + `anthropic-version` 及分页）和 Gemini（`x-goog-api-key`、`models/` 前缀清理及分页），并在代理仅接受 Bearer 鉴权时自动回退。Claude 原生协议支持自适应思考（`thinking.type=adaptive` + `output_config.effort`）及旧代预算模式（`budget_tokens`），自动过滤思考块；Gemini 原生协议支持 `user / model` 多轮角色映射、`thinkingConfig`（2.5 系列 `thinkingBudget` 与 3/4 系列 `thinkingLevel`）、自动跳过 `thought` 思考分片，并提取 `usageMetadata.thoughtsTokenCount` 作为推理 token 用量。
- **现代化界面**：卡片式布局、分组侧边导航，支持浅色/深色主题切换（跟随系统并记住选择），适配桌面与移动端。
- **编辑站点**：在“站点配置”点击站点卡片上的“编辑站点”，修改名称和 Base URL，保存后立即刷新。保留站点 ID、启用状态、API Key、模型和历史记录；已提交的归因检测沿用原配置，新提交的检测使用更新后的信息。
- **模型批量管理**：在站点配置中按全部站点、单站点或 Key 筛选、搜索并勾选模型，每次最多删除或替换 500 个模型 ID。支持精确 ID 匹配、区分大小写的文本替换和结果预览；同一 Key 下的重复 ID、空 ID 或正在检测的模型会阻止整批替换。删除会取消所选模型未完成的归因检测；替换后需重新检测，历史记录保留。
- **模型收藏**：在总览的模型状态中收藏或取消收藏，收藏列表显示在模型状态上方，包含相同的检测状态、归因、Juice、糖果、最近检测和操作；刷新页面或重启后仍保留收藏。
- **最近检测分组**：主页“最近检测”分组列出今天（浏览器本地时间）完成过检测的模型（含失败的检测），按最近检测时间从新到旧排列，跨天后自动清空，取代原按最近 10 次归因正确率筛选的分组。表头的 Juice、糖果按钮可刷新本组模型。
- **主页分组折叠**：点击“最近检测”“收藏模型”“模型状态”的标题，可分别展开或收起。默认展开，收起后保留标题和模型数量，搜索筛选随模型状态表一起隐藏；各组状态独立保存在当前浏览器，自动刷新、切换页面及重新打开后仍保留。
- **模型状态排序**：点击“模型状态”表的“最近检测”标题，首次按从新到旧排序，再次点击切换为从旧到新；未检测模型始终置后，相同时间保持原有顺序。点击“站点”标题恢复原有站点 → Key → 模型顺序。搜索、状态筛选及自动刷新保留当前排序，重新打开页面恢复默认顺序。
- **主检测方式切换**：在“设置 → 主要检测方式”选择 ModelTrace（默认）或 HLWY 随机数统计指纹，保存后手动与定时检测均使用所选方式。已排队任务保留提交时的方式、基准、采样次数和反针对设置，历史结果不变。
- **HLWY 检测**：参考 [hlwy-ai-checker](https://github.com/hanlinwenyuan/hlwy-ai-checker/tree/7bddead107da09ddec459522df4b74eb0c7f8ac6)，每次独立请求输出 1–355 的随机数，固定 `temperature=1`、`max_tokens=256`，以众数匹配、余弦相似度和 JS 散度计算匹配度。默认 100 次，可设 40–1000 次，至少 40 个有效样本才能生成报告；连续失败 5 次停止派发新请求，已发出的请求会收尾。单模型采样默认 5 路并发，可设 1–50，与上游一键检测一致；模型之间沿用全局并发模型数限制，最大采样请求并发约为两者乘积，遇到限流可降低采样并发。支持取消及 OpenAI Chat Completions / Anthropic Messages / Google Gemini GenerateContent 接口，统计报告采样完成后立即保存并展示，Juice 与糖果随后补充，等待附加检测期间仍占用模型并发名额；取消附加检测保留已生成的统计报告。内置该上游版本的 7 个基准，匹配度不等于身份概率，也不能直接证明降智或掺假。
- **HLWY 反针对模式**：在 HLWY 设置中单独开启（默认关闭）。所有语言已默认添加随机空格和空行；开启后再额外随机插入一个空格，避开首尾和两个数字之间，避免改变数字范围；详情保存当次状态及实际提示词。这是提示词扰动，不保证中转站无法识别检测。
- **HLWY 基准管理**：在“指纹库 → HLWY 基准”点击“从上游更新基准”可立即同步默认基准，也可导入上游 JSON 基准数组或单个对象（需要 355 项分布及 `stats.mode`），保存后优先使用自定义基准；点击“恢复默认基准”或清空并保存可恢复默认。程序启动后自动从上游 `baselines/index.json` 获取文件列表并同步默认基准，每 6 小时检查更新。完整下载并校验后才替换默认基准，缓存保存在数据目录的 `hlwy-default-baselines.json`；网络或数据异常时保留上次缓存，首次离线使用内置基准。同步不覆盖自定义设置或已排队任务的基准快照。对可信来源运行 HLWY 检测后，可从详情导出本次采样为基准。此基准与 ModelTrace 指纹库独立，设置中的 ModelTrace 挑战题目数不作用于 HLWY。来源与 LGPL-2.1 许可见 [第三方声明](THIRD-PARTY-NOTICES.md)。
- **检测与归因（ModelTrace v6）**：手动或定时运行，每次 3–6 题可配置；单个模型的挑战请求默认 3 路并发（“设置 → ModelTrace → 挑战并发数”，1–6），结果按题目顺序保存。挑战题与上游一致：长度 308–342 且同批互不重复，开头、动作、取值范围、重复说明和分隔符措辞在同批题目中轮换。归因采用上游 Absolute-Dominance v6：对每份回答提取 CDF/PL 残差、AR-Fisher、多视角 Markov 与几何等特征，经 5 个成对视图、6 通道 vMF、地标核回归与近亲专家联合打分，输出库内模型与“未知 / 库外模型”的联合概率（合计 100%）。仅当最高候选绝对概率 ≥ 46%、领先次优 ≥ 1.65 倍且领先库外 ≥ 1.40 倍时判定归因，否则“拒绝归因”并给出原因（库外概率过高、近亲区分度不足或绝对概率不足）。模型列表中拒绝归因显示为红色“拒绝归因 · 库外 x%”，最近检测以紫色标记；详情展示判定、阈值、全部候选与库外概率、分布相似度、家族概率和各题耗时。
- **随机多轮封装**：所有题目（ModelTrace 归因、HLWY 每次采样、Juice 各种问法、三次糖果检测及在线指纹采集）都以三条消息发送：`user: 随机问候 → assistant: 随机回复 → user: 真实问题`。每题从中文、英语、日语、韩语、法语、西班牙语、德语、葡萄牙语中随机选择一种语言，再独立选择同语言的问候和回复，共 72 种组合；不额外调用模型生成寒暄，不改动真实题目。同题重试及协议回退复用该次对话，新题重新随机。详情中的题目仍显示真实问题。前置上下文可能影响模型输出，已有指纹库和统计基准不会自动重新校准。
- **题目语言**：在“检测设置 → 通用设置 → 题目语言”独立配置归因及糖果第一、第二、第三题的语言，四项默认中文，均支持中、英、日、韩、法、西、德、葡 8 种语言。归因语言同时用于 ModelTrace、HLWY 和在线指纹采集；三道糖果题可以混用不同语言。所有语言均自动随机插入空格和空行，真实发送的归因/糖果题目随结果保存。手动、定时归因任务及单独糖果刷新在提交时保存语言，之后更改设置不影响已排队任务；历史结果不变，旧版本升级后新增选项默认中文。语言与空白变化可能改变归因分布，已有指纹库和统计基准不会自动重新校准。
- **在线采集指纹**：在“指纹库 → 采集模型指纹”选择可信来源模型、保存方式和指纹标识。采集题数可自行输入，默认 10 题，至少 3 题。可在“指纹采集任务”或首页任务区查看进度和停止采集。选择“新建自定义库”时，完整采集后自动启用生成的库。选择“累加到已有自定义库”时，同一模型标识会累加有效回答数和数字频次，并更新匹配质心。新标识会添加到目标库。失败或取消的任务只保留进度和状态。v6 默认库需要用全部原始回答整体重新训练，无法直接追加指纹，因此自定义库（包括以默认库为基础新建的库）沿用旧版（55a2e4a）固定特征空间，检测结果见“自定义指纹库与联合匹配”。
- **Juice 检测**：仅 GPT（含 ChatGPT、提供商前缀）模型每轮归因题目结束后检测一次，在归因模型右侧、最近检测浮层和详情中显示。参考 [LINUX DO 的多种问法](https://linux.do/t/topic/2457629)，内置 9 条独立文案（XML、算式、中英文直问）；拒答、空回复或非整数时更换文案，取得整数即停止，每条每轮最多尝试一次。按接口地址＋模型＋具体文案持久化尝试次数和正常次数，优先正常率最高的文案；同率优先成功样本多的，再按默认顺序（XML 优先）。网络、鉴权等接口故障停止本轮且不计入文案正常率，取消立即停止。Juice 不再显示“未通过”：未取得有效整数显示“未获取”，接口或响应格式异常显示“错误”。浮窗和详情展示本次题目、回复及具体失败原因（如空回复、拒答、输出截断、内容过滤或 HTTP 错误），保存时隐藏 API Key；自动换问法时展示最后一次尝试，成功后清除失败原因。旧失败记录若未保存原因，会明确提示重新检测。旧记录及不适用模型显示 `—`，未成功显示“未获取”，不影响归因结果。正常仅指可解析为非负整数，数值为模型自报，并非官方预算指标。
- **糖果检测**：每轮检测额外执行三次独立糖果请求：三题可在“检测设置 → 通用设置 → 题目语言”分别选择中文、英语、日语、韩语、法语、西班牙语、德语或葡萄牙语，各自默认中文，保留原题数量、手感辨形和两种配对条件。第二题保留关键词空格、Tab 和换行扰动，第三题保留关键词空格扰动；每道新题均额外随机插入空格和空行，不拆分数字、不删除已有空白，非空白字符不变。同题重试及协议回退复用生成后的题目；详情保存实际发送的题目，旧记录保留原语言。随机空格降低请求重复的概率，但不能保证绕过渠道缓存。三次分别判分，前面的检测接口错误仍继续后续检测，支持单个模型或全部模型单独刷新，在各模型表、最近检测浮层和详情中展示结果、题目与回复。题目与判分规则参考 [haowang02/codex-candy-eval](https://github.com/haowang02/codex-candy-eval/blob/29127fa5a12fb7654e865f684dcaf55ade181349/codex_candy_eval.py)：回复中出现前后非数字的 `21` 即通过，否则未通过；接口异常显示错误，不影响归因结果。沿用上游的文本匹配判分，不分析推理过程是否正确。通过已配置的模型 API 调用，无需本地 Codex CLI；不复现上游 CLI 的上下文。替换原“是/否检测”，旧单测、双测记录保留已有结果，缺少的检测显示未测，重新检测后补齐。
- **糖果用时与分组刷新**：糖果列第一行显示 `通过1(1234) 通过2(2048)`，第二行显示第三测 `通过3(789)`，括号内为各次推理 token；未返回 token 显示 `—`，未运行的检测显示对应编号，例如 `未测3(—)`。每次的题目、回复和独立用时保存并在浮层、详情展示，结果列不显示思考等级。“收藏模型”和“最近检测”分组的 Juice、糖果表头支持刷新本组模型；Juice 仅刷新支持的 GPT 模型，糖果跳过已排队或运行的模型。
- **糖果后台刷新**：单个/全部刷新先写入 SQLite 队列，由后台执行，刷新或关闭页面不会取消任务。页面恢复后显示排队/运行状态，同一模型正在排队或运行时拒绝重复提交；全部刷新自动跳过这些模型。按并发模型数限制糖果刷新并发。程序重启后，未开始的任务继续排队，已运行但未完成的任务显示中断，可手动重新开始。
- **糖果思考等级与用量**：在“检测设置”选择接口默认（初始值）、`none`、`minimal`、`low`、`medium`、`high` 或 `xhigh`，同样作用于三次糖果请求。显式等级按接口协议发送：OpenAI（Codex）发送 `reasoning.effort`（回退 Chat Completions 时发送 `reasoning_effort`），Claude（Claude Code）映射为 `thinking` / `output_config.effort`（旧代 Claude 3.7/4.5 使用 `budget_tokens`），Gemini 映射为 `thinkingConfig`（2.5 系列 `thinkingBudget`，3/4 系列 `thinkingLevel`），需接口和模型支持；失败时不会去掉等级或切换到不支持该参数的协议。不支持思考等级的模型请选择接口默认。自动检测和单独刷新均保存当次请求等级及接口返回的推理 token（OpenAI Responses `usage.output_tokens_details.reasoning_tokens` / Chat Completions `usage.completion_tokens_details.reasoning_tokens`、Gemini `usageMetadata.thoughtsTokenCount` 等），模型表在三次状态后分别显示推理 token，浮层与详情标注 `Reason Tok`；未返回用量或旧记录显示 `—`，返回 `0` 则显示 `0`，不以总输出 token 估算。修改设置不改变历史记录，记录的等级是请求值，并非服务端执行等级的证明。字段参考 [OpenAI 官方文档](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)。
- **丹顶鹤骑行检测**：参考 Simon Willison 的 [“鹈鹕骑自行车”SVG 测试](https://simonwillison.net/2024/Oct/25/pelicans-on-a-bicycle/)，将主角改为丹顶鹤，让模型直接生成 SVG，观察鸟类辨识度、车轮和车架结构、肢体与车把及脚踏的空间关系。在模型状态、收藏和最近检测分组的“丹顶鹤骑行”列手动开始，不参与完整和定时归因检测；后台队列持久化，刷新或关闭页面不会中断，服务重启后未开始任务继续执行，运行中的任务标记为中断。列内显示缩略图，点击查看最近 20 次历史、大图、题目、完整回复、展示用 SVG、耗时和推理 token，并可下载 SVG。新一轮失败或排队时仍保留最近成功图的预览。题目语言在“检测设置 → 丹顶鹤骑行 → 丹顶鹤骑行题目语言”独立设置，默认中文，支持中、英、日、韩、法、西、德、葡 8 种语言，入队时保存语言快照，实际题目带随机空白并随记录保存。使用现有 OpenAI / Claude (Anthropic) / Gemini 接口，流式请求避免长时间无响应，兼容普通 JSON 返回；无需 Python 或额外图像生成服务。展示前校验 SVG 并移除脚本、事件、外部资源和嵌入网页，原回复以文本保留。“已生成”仅表示取得有效 SVG，不自动判定画面质量、模型身份或是否降智。
- **丹顶鹤骑行思考等级**：在“检测设置 → 丹顶鹤骑行”独立选择思考等级，默认 `medium`（中），支持接口默认、`none`、`minimal`、`low`、`medium`、`high` 和 `xhigh`。新安装及旧版本升级后的设置均默认中思考；入队时保存等级快照，浮层和历史详情显示当次等级，修改设置不影响已排队任务和历史记录。显式等级按当前协议发送（OpenAI / Codex `reasoning.effort` 或 `reasoning_effort`、Claude Code `thinking` / `output_config.effort`、Gemini `thinkingConfig`），需要模型及接口支持，不支持时检测失败；不支持思考等级的模型请选择“接口默认”。升级前已有任务和历史记录保留原来的接口默认行为。
- **丹顶鹤骑行模拟上下文**：在首页触发丹顶鹤骑行检测（或历史弹窗点击“开始新检测”）时弹出模态窗口，手动选择“普通上下文”（默认）或“10k+ 模拟上下文”，不再作为全局检测设置。选择“10k+ 模拟上下文”会在本地生成至少 64 轮交替的 `user / assistant` 历史对话，涵盖中性的记录整理和计算，最后追加所选语言的绘图题目，一次发送给模型；不额外请求模型生成历史对话。历史上下文不少于 60,000 字符，按约 4 字符/token 估算为 15k+ tokens，实际 token 数随模型分词方式而异，会增加输入用量和耗时。选择“普通上下文”时沿用一轮随机问候。单次提交的类型快照随任务保存，重试及协议回退复用完整对话，历史详情可查看当次上下文类型与实际 U/A 对话；升级后的旧任务和旧记录默认普通上下文。
- **世界地图检测（内部保留）**：参考 LINUX DO 社区的“仅凭已有地理知识重建世界海陆地图”测试（[新的降智评估方法](https://linux.do/t/topic/2980148)、[重绘世界地图](https://linux.do/t/topic/2987708)）。不参与完整检测和定时检测，已从主列表和题目语言设置中隐藏，内部仍可通过 `POST /api/models/{id}/world-map` 手动开始；任务写入后台队列，刷新或关闭页面不会中断。题目末尾附加交付说明，要求模型在唯一的 ```python 代码块中给出脚本，并在工作目录写出 `world_map_matrix.csv`（可同时写出 PNG）。服务端在临时目录中以清空的环境变量运行脚本（限时 180 秒，模型请求超时 30 分钟；请求使用流式 SSE，避免 Cloudflare 等网关在模型长时间思考时 100 秒无响应返回 HTTP 524，网关不支持流式时自动按普通 JSON 解析），严格校验 90×180 的 0/1 矩阵后，按“白色陆地、黑色水域、最近邻放大”自行生成 180×90 与 1440×720 PNG。原缩略图与历史弹窗代码保留，可通过内部 `openWorldMapHistory(modelId, null)` 查看最近 20 次的大图、陆地占比、脚本、运行输出、题目与完整回复，并下载 PNG、CSV 和脚本；每个模型只保留最近 20 次，超出的记录及本地文件（`<数据目录>/world-maps`）自动删除。题目语言仍可通过设置接口的 `worldMapLanguage` 独立配置（8 种语言，默认中文），题干随机插入空白，交付说明保持原样。Docker 镜像内置 Python 3、numpy 和 Pillow，以 nobody 身份运行脚本，并将数据目录设为仅属主可访问；其他环境需自行安装 Python 3 并加入 PATH（或用 `WorldMap__Python` 指定解释器），找不到时检测直接失败且不请求模型。注意：脚本由模型生成，运行时仍可访问网络；非 Docker 环境下与本程序同权限运行，请仅用于可信渠道。陆地占比仅供参考，不做自动判分。
- **结果通知**：Webhook、PushDeer，支持仅失败通知、测试发送和发送记录。
- **本地运行**：Windows、macOS 单文件自包含版本，启动后自动打开浏览器，新安装免登录。Windows 版在系统托盘运行，数据通过 SQLite 持久化。
- **容器部署**：Docker Compose、GHCR 镜像，推送版本 tag 自动构建 Release。

> v6 的库内概率与库外概率合计为 100%。“拒绝归因”表示样本不足以确认属于库内任一模型（可能是未收录型号、强系统提示词干扰或近亲难以区分），并不等于判定掺假。gpt-6.1-sol 与 gpt-6-astra 的输出分布非常接近，二者之间的分辨可能不准确（高推理强度下尤为明显）；Claude Code 的系统提示词会影响模型偏好，测试结果偏差较大。超过 3 份有效回答时沿用 v6 的 3 查询参数。自定义库联合匹配为旧版闭集概率，只在候选集合内比较。

## 快速开始

### 桌面版

从 GitHub Release 下载并完整解压：

| 平台 | 文件 | 启动方式 |
| --- | --- | --- |
| Windows x64 | `TrueModel-win-x64.zip` | 双击 `TrueModel.exe` |
| macOS Intel | `TrueModel-osx-x64.zip` | 双击 `Start TrueModel.command` |
| macOS Apple Silicon | `TrueModel-osx-arm64.zip` | 双击 `Start TrueModel.command` |

程序为单个自包含可执行文件，内含 .NET 运行时、网页、默认指纹库和 SQLite 原生库，无需安装 .NET 或 Python。首次运行会将内置文件释放到系统缓存目录。压缩包附带说明、许可和 macOS 启动脚本，每个压缩包提供 `.sha256` 校验文件。

桌面服务仅监听本机，新安装启动后直接打开浏览器进入主界面。Windows 版双击启动时隐藏命令行窗口，关闭浏览器后仍可从系统托盘再次打开。双击托盘图标或再次双击程序会打开现有实例的网页。右键托盘图标可打开数据目录或退出程序。macOS 版使用启动脚本打开服务，在终端按 `Ctrl+C` 可退出，首次运行按系统提示允许打开程序。

数据保存在用户本地应用数据目录的 `TrueModel` 文件夹，Windows 通常为 `%LOCALAPPDATA%\TrueModel`。升级只需替换程序，备份时同时保留数据库和 `keys` 目录。桌面版升级后默认免登录，已有管理员账号仍保存在数据库中。设置 `Admin__RequirePassword=true` 后可用原账号登录。

### Docker

在同一目录创建 `compose.yml` 和 `.env`，使用 GHCR 镜像 `ghcr.io/aiqinxuancai/truemodel` 部署。

**compose.yml**

```yaml
services:
  truemodel:
    image: ghcr.io/aiqinxuancai/truemodel:${TRUEMODEL_VERSION:-latest}
    restart: unless-stopped
    ports:
      - "${HTTP_BIND_ADDRESS:-127.0.0.1}:${HTTP_PORT:-8080}:8080"
    environment:
      ASPNETCORE_HTTP_PORTS: "8080"
      DataDirectory: /data
      Desktop__Enabled: "false"
      Admin__Username: ${ADMIN_USERNAME:-admin}
      Admin__Password: ${ADMIN_PASSWORD:-}
      Admin__RequirePassword: ${ADMIN_REQUIRE_PASSWORD:-}
    volumes:
      - ./data:/data
```

**.env**

```dotenv
# 使用 latest，或填写 GHCR 中已发布的版本标签
TRUEMODEL_VERSION=latest
HTTP_PORT=8080
```

**启动与更新**

```bash
docker compose --env-file .env -f compose.yml pull
docker compose --env-file .env -f compose.yml up -d
```

默认只在 Docker 主机本地开放端口，新安装直接访问 `http://localhost:8080`。可通过 `HTTP_PORT` 更改端口。远程访问时，将 `HTTP_BIND_ADDRESS` 设为所需的主机网卡地址，并在 `.env` 设置 `ADMIN_REQUIRE_PASSWORD=true` 和至少 12 个字符的 `ADMIN_PASSWORD`。`ADMIN_USERNAME` 默认是 `admin`。更新镜像时再次执行以上两条命令。

数据库、站点配置、检测记录和加密密钥保存在当前目录的 `./data` 中，备份时保留整个目录。管理员用户名和密码仅在还没有账号时用于初始化，已有账号继续使用数据库中的凭据。检测和通知参数在 Web 页面配置。

也可以在源码仓库中本地构建：

```bash
docker compose -f TrueModel/docker-compose.yml up -d --build
```

此源码构建方式使用 `truemodel-data` 命名卷保存数据。

### 源码运行

安装 .NET 10 SDK 后：

```powershell
dotnet run --project TrueModel
```

Windows 上的普通构建和 Visual Studio 启动均默认使用桌面模式。系统会在绑定时分配空闲的本机端口，程序在系统托盘运行并自动打开实际监听的地址。需要从终端运行服务时，可设置 `Desktop__Enabled=false` 后执行上述命令，并访问 `http://localhost:5168`。

macOS 和 Linux 的源码运行默认使用服务端模式，访问 `http://localhost:5168`。设置 `Desktop__Enabled=true` 可启用桌面模式，由程序选择本机随机端口并自动打开浏览器。

## 自定义指纹库与联合匹配

默认库使用 ModelTrace v6 单独评分（含库外拒绝）。v6 库由全部原始回答整体训练而成，无法在本地追加模型，因此自定义库使用旧版（55a2e4a）固定特征空间：检测时，所有已启用的自定义库与内置旧版 55a2e4a 库作为一组候选，按旧版算法（统一全局稳健数字指纹）闭集联合匹配，结果在检测详情的“自定义库联合匹配”中单独显示，拒绝归因的提示中也会列出自定义库最高候选，但不改变 v6 判定。模型标识重复时，优先使用最新创建的已启用自定义库中的记录。每次检测使用提交时的指纹库版本及优先顺序。

可导入旧版 ModelTrace JSON（v6 格式的库只能作为默认库，导入时会被拒绝），或新建空指纹库后手动添加或采集指纹；新建空库与以默认库为基础的采集均使用内置旧版特征空间。自定义库有一条指纹即可启用，支持独立停用和导出。默认库始终参与匹配，并通过“从上游更新默认库”维护。旧库只保存归一化质心时，首次累加根据已有回答数估算历史质心权重。新版指纹保存合并质心所需的数据，支持连续累加及导出后再导入。

## 通知设置

在 **通知** 页面配置并保存后，可点击“发送测试通知”验证：

| 通道 | 配置 | 发送内容 |
| --- | --- | --- |
| Webhook | HTTP/HTTPS URL | POST JSON：批次、成功数量、耗时、各模型归因摘要 |
| PushDeer | 推送接口和 PushKey | 支持 [官方服务及自建服务](https://github.com/easychen/pushdeer)，发送结果摘要 |

默认关闭通知；可选择仅失败或取消时发送。URL 与 PushKey 加密保存，留空保留原值，可显式清除。通知不包含 API Key 和模型原始响应；失败不会改变检测结果，在“最近发送记录”查看状态。

Webhook 示例：

```json
{"event":"detection.completed","runId":1,"status":"Completed","durationMs":120000,"total":2,"succeeded":2,"results":[]}
```

## 配置与发布

| 环境变量 | 用途 |
| --- | --- |
| `Admin__Username` / `Admin__Password` | 可选。提供密码时启用登录，密码至少 12 个字符。首次配置时创建管理员账号 |
| `Admin__RequirePassword` | 设为 `false` 可免登录并保留账号，设为 `true` 则要求已有账号或提供初始密码。留空时，桌面版根据是否配置 `Admin__Password` 决定，服务端根据是否已有管理员账号决定 |
| `DataDirectory` | 指定数据与加密密钥存放目录 |
| `Desktop__Enabled` | 桌面模式，仅监听本机 |
| `Desktop__OpenBrowser` | 是否自动打开浏览器，默认开启 |

检测使用 ModelTrace 的请求格式、有效阈值和重试规则，单次请求超时 240 秒。Web 设置保存每次题目数、挑战并发数、调度间隔和并发数。

提交 PR、手动触发或推送 `v*` tag 时，GitHub Actions 运行测试，并分别构建、打包和验证 Windows x64、macOS Intel、macOS Apple Silicon 三个单文件桌面版本。版本 tag 额外创建 GitHub Release，上传压缩包和 SHA-256 校验文件，同时发布 `ghcr.io/<owner>/<repo>:<version>` 和 `latest` 镜像。NuGet 依赖和 Docker 构建使用缓存。

```bash
dotnet test TrueModel.slnx -c Release
```

本地验证 Windows 单文件发行包（PowerShell 7）：

```powershell
dotnet build TrueModel/TrueModel.csproj -c Release -o artifacts/windows-project-build
dotnet publish TrueModel/TrueModel.csproj -c Release -r win-x64 -p:PublishProfile=Desktop -o artifacts/single-file-app
./scripts/package.ps1 -Rid win-x64
./scripts/smoke-release.ps1 -Rid win-x64 -WindowsProjectBuildDirectory artifacts/windows-project-build
```

macOS 在对应架构的机器上使用 `osx-x64` 或 `osx-arm64` 执行发布、打包和冒烟测试，冒烟脚本只需传 `-Rid`。`Desktop` 发布配置启用自包含单文件和默认桌面模式，环境变量 `Desktop__Enabled` 可覆盖启动模式。

测试包含 v6 推理与上游 Python 实现的逐候选对照（真实响应与边界样本，偏差小于 1e-9）、旧版自定义库归因对照、3/6 题配置、挑战并发、协议回退、免登录模式、可选管理员鉴权、配置持久化和通知结果。桌面构建从压缩包提取单个程序到空目录，验证配置端口被占用时的免登录启动、内置网页和指纹库，以及重启后的设置、站点、Key 和模型持久化。Windows 冒烟测试还验证普通构建默认启用桌面模式，普通构建和发布包的可执行文件均使用图形子系统。
