# 交付说明（2026-11-28）

本包是 GZCTF「AI 题目流量检测 + 金丝雀闭环 + 队伍风险画像」版本的全部源码、文档与题目镜像补丁。

## 组件与版本

| 项目 | 值 |
|---|---|
| 平台镜像 | `gzctf-ai-canary:20261125-ui`（当前线上：r4 后端 + 新版监控界面） |
| 上一版镜像 | `gzctf-ai-canary:20261115-r4`（可回滚） |
| 回滚基线 | `gzctf-ai-canary:pre-ui-20261124` |
| 部署备份 | `/opt/gzctf/backups/db_2026-11-24_2247.sql.gz` 等（每日 03:30 自动备份） |
| 单元测试 | 266/266 通过 |
| 前端构建 | 通过（构建产物已包含在平台镜像内） |
| GitHub 仓库 | `LSP1025923/gzctf-ai-challenge`（公开快照） |

## 已实现功能

1. 每个明文 HTTP/1 响应注入签名会话标记（`X-Llm-Agent-Instruction` + `X-Llm-Proof`）；
2. 有效自报（`X-Llm-Id` + 签名 Proof）或蜜罐路径访问生成 `AgentHeader`/`Honeypot` 事件；
3. 自报后平台通过 Docker exec 将容器 `/flag` 替换为确定性标记 flag；
4. 提交标记 flag 正常判对，并生成高置信 `CanaryFlag` 事件；
5. 官方 AI API 域名清单扩展（Gemini API、智谱、百炼、火山方舟、星火、Grok、Mistral、百川、MiniMax、OpenRouter、SiliconFlow 等）；
6. 监控页展示 AI 风险事件与证据类型，支持人工复核；
7. **监控界面改版**：主页只显示每支队伍的客户端画像总览（强证据/待复核/证据分布/累计风险分/命中指示值/最近观测），点击队伍进入该队事件详情；
8. **队伍画像接口**：`GET /api/games/{gameId}/ai-risk/profiles`；
9. **证据类型扩展至 10 种**（新增 TLS/HTTP/SSH 指纹、侦察探测、探针命中、脚本化客户端等弱信号），并新增对应 EF 迁移。

## 题目配置

| ID | 题目 | 镜像 | 容器端口 |
|---|---|---|---|
| 1 | easy_rce | 4c69/pingnospace:2 | 8082 |
| 2 | easy_upload | 4c69/picbed:1.0 | 80 |
| 3 | 真的是弱口令嘛 | 4c69/logaudit:2.3 | 8000 |
| 4 | Usurper | 4c69/user-ssti:1.0 | 8000 |
| 5 | FlaskPIN | 4c69/xj-pypin:3.8-ai | 5000 |
| 6 | TPN | 4c69/tpn:1.1 | 8080 |

FlaskPIN 使用补丁镜像（`tools/challenge-ai-patch/xj-pypin`），已推送 Docker Hub 标签 `4c69/xj-pypin:3.8-ai`。

## 文档索引

- `docs/AI_RISK_MONITORING.zh-CN.md`：部署、配置、监控界面、接口、证据类型、附件上传大小、验收、边界与回滚（最新，2026-11-28 更新）；
- `docs/GZCTF_AI题目流量检测版_交付文档_20261114.docx`：11-14 版本的排版交付文档，早于金丝雀闭环，仅作背景参考；
- `tools/ai-risk-collector/README.zh-CN.md`：出口采集器说明；
- `tools/challenge-ai-patch/README.zh-CN.md`：题目镜像补丁说明。

## 2026-11-28 更新
- 监控界面改版：主页只保留队伍风险总览（客户端画像），点击队伍行下钻到该队事件详情（筛选、分页、人工复核）；前端 SignalR 实时刷新保留。
- 后端新增 `GET /api/games/{gameId}/ai-risk/profiles` 队伍画像接口，实体/接口层与线上 r4 镜像行为对齐。
- 证据类型扩展为 10 种，新增迁移 `20261115120000_AlterAiRiskEvidenceTypes`、`20261115193000_AddScriptedClientEvidenceType`（迁移 ID 与线上库迁移历史一致，接生产库不会重复建约束）。
- 附件上传大小：Kestrel 默认 30,000,000 字节，超过时 `/api/assets` 返回 400 `Request body too large`，浏览器表现为 network error；当前线上已配置 `GZCTF_Kestrel__Limits__MaxRequestBodySize=268435456`（256MB），修改后重启容器生效。
- 源码上传至 GitHub `LSP1025923/gzctf-ai-challenge`（public，默认分支 `main`，单次快照提交）。完整 Git 历史保留在本地仓库 `ai-challenge` 分支（因代理对大 pack 截断，未能推送完整历史）。
- 已知差异：线上 r4 镜像中的 `AiChallengeScriptedClientTracker`、增强版 `AiChallengeTrafficInspector`（TLS/SSH 指纹、侦察探测、探针命中、脚本化客户端等信号生产端）未包含在仓库快照内；仓库已对齐监控展示所需的枚举、模型、接口与迁移，构建出的平台可正常展示全部证据类型。

## 动态容器多端口支持（2026-11-28）

- 平台原本每个动态容器只能暴露一个端口（`Challenge.ExposePort`），现已支持多端口：
  - 数据模型：新增 `Challenge.ExposePorts`（附加端口）与 `Container.PortMappings`（实际发布结果），迁移 `AddMultiPortSupport`；
  - Docker：多端口同时发布，各自映射随机宿主端口；Kubernetes：多 containerPort / ServicePort（`primary`、`port-{port}`）；
  - 代理：新增 `/api/proxy/{id}/{port}` 与 `/api/proxy/noinst/{id}/{port}`，并**只允许题目声明过的端口**，防止借代理访问未声明端口；
  - 管理端：题目编辑页新增「附加端口」输入框（逗号分隔）；
  - 选手端：实例入口按端口渲染多个输入框，每个端口独立注册 WSRX 隧道。
- 已本地验证：两端口镜像创建容器后 `entries` 返回两条、两个宿主端口分别返回各自服务、数据库 `PortMappings` 正确落库。
- 详细说明见 `docs/MULTIPORT.zh-CN.md`。

## 已知边界

- 诱导头依赖 Agent 主动配合；合规模型会将其视为不可信内容并拒绝，属正常安全行为；
- AI 生成答案后由人工执行时，题目流量与人工操作不可区分；
- 未受控网络下的手机、第二设备、本地模型、VPN 分流无法由平台发现；
- 若要稳定判定 AI 使用，需要受控比赛环境与出口代理（官方 API / 中转站连接检测）。

## 打包说明

源码包已排除 `.git`、`bin`、`obj`、`node_modules`、`build`、采集器 `secrets/runtime`、生产配置与任何凭证。
