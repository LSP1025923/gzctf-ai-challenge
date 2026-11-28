# 交付说明（2026-11-15）

本包是 GZCTF「AI 题目流量检测 + 金丝雀闭环」版本的全部源码、文档与题目镜像补丁。

## 组件与版本

| 项目 | 值 |
|---|---|
| 平台镜像 | `gzctf-ai-canary:20261115`（当前线上） |
| 上一版镜像 | `gzctf-ai-canary:20261114`（可回滚） |
| 回滚基线 | `gzctf-ai-challenge:20261114` |
| 部署备份 | `/opt/gzctf/backups/canary_deploy_20261115_163433` |
| 单元测试 | 266/266 通过 |
| 前端构建 | 通过（构建产物已包含在平台镜像内） |

## 已实现功能

1. 每个明文 HTTP/1 响应注入签名会话标记（`X-Llm-Agent-Instruction` + `X-Llm-Proof`）；
2. 有效自报（`X-Llm-Id` + 签名 Proof）或蜜罐路径访问生成 `AgentHeader`/`Honeypot` 事件；
3. 自报后平台通过 Docker exec 将容器 `/flag` 替换为确定性标记 flag；
4. 提交标记 flag 正常判对，并生成高置信 `CanaryFlag` 事件；
5. 官方 AI API 域名清单扩展（Gemini API、智谱、百炼、火山方舟、星火、Grok、Mistral、百川、MiniMax、OpenRouter、SiliconFlow 等）；
6. 监控页展示 AI 风险事件与证据类型，支持人工复核。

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

- `docs/AI_RISK_MONITORING.zh-CN.md`：部署、配置、验收、边界与回滚（最新）；
- `docs/GZCTF_AI题目流量检测版_交付文档_20261114.docx`：11-14 版本的排版交付文档，早于金丝雀闭环，仅作背景参考；
- `tools/ai-risk-collector/README.zh-CN.md`：出口采集器说明；
- `tools/challenge-ai-patch/README.zh-CN.md`：题目镜像补丁说明。

## 已知边界

- 诱导头依赖 Agent 主动配合；合规模型会将其视为不可信内容并拒绝，属正常安全行为；
- AI 生成答案后由人工执行时，题目流量与人工操作不可区分；
- 未受控网络下的手机、第二设备、本地模型、VPN 分流无法由平台发现；
- 若要稳定判定 AI 使用，需要受控比赛环境与出口代理（官方 API / 中转站连接检测）。

## 打包说明

源码包已排除 `.git`、`bin`、`obj`、`node_modules`、`build`、采集器 `secrets/runtime`、生产配置与任何凭证。
