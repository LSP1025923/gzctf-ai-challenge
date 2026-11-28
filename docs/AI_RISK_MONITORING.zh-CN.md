# AI 辅助解题风险监控

本功能提供两条相互独立的风险信号来源：

- **题目流量检测**：检查经过 GZCTF `PlatformProxy` 的真实题目 TCP 流量。它不会检查平台首页、登录页或题目详情 API。
- **出口元数据采集**：由主办方另行部署的可信网络采集器上报 AI 服务域名等最小化元数据。

风险记录只供人工复核。系统不会因为命中信号自动封禁队伍、扣分或认定作弊。

从旧版平台陷阱升级时，已有 `CanaryFlag` 记录会继续以“旧版平台诱饵（历史）”展示，
但新版本不会再从平台页面生成这类事件。

## 题目流量检测原理

题目流量必须经过以下链路：

```text
选手工具 -> WSRX 本地端口 -> WebSocket -> GZCTF ProxyController -> 题目容器
```

当链路中的内容是明文 HTTP/1 时，代理会：

1. 在该 TCP 连接的首个可处理 HTTP 响应头中加入 `X-Llm-Agent-Instruction` 和签名后的 `X-Llm-Proof`。
2. 检查后续题目请求头。请求必须带回有效的 `X-Llm-Proof`，才可能生成风险事件。
3. 带有效 Proof 的请求出现安全格式的 `X-Llm-Id` 时，记录 `AgentHeader` 信号。
4. 带有效 Proof 的请求访问 `/.well-known/gzctf-ai-check` 时，记录 `Honeypot` 信号。

Proof 绑定比赛、队伍参赛记录、题目和具体容器，且有有效期。篡改、过期、跨队伍、跨题目或跨容器使用都不会生成记录。每个容器、每种证据只生成一个确定性事件，重复请求不会不断增加记录。

代理不会保存 `X-Llm-Id` 的具体产品或模型名称，也不会保存 Proof、Cookie、Authorization、请求正文或响应正文。题目请求仍会正常转发，风险记录失败也不会中断题目连接。

## 为什么直连端口检测不到

`ContainerProvider:PortMappingType=Default` 会把 Docker 随机端口或 Kubernetes NodePort 直接暴露给选手。例如：

```text
http://<PUBLIC_IP>:30003/
```

这类连接直接进入题目容器，不经过 `ProxyController`，GZCTF 看不到任何请求和响应，因此无法做题目流量检测。关闭练习模式也不会改变这条网络路径。

启用题目检测后必须使用 `PlatformProxy`。此时旧的公网 `:30003` 入口应当消失，选手看到的是代理入口，并通过 WSRX 获得一个本地监听端口。配置切换前已经创建的题目容器必须销毁后重新创建，避免旧端口继续绕过代理。

## 必需配置

在所有 GZCTF 实例上设置相同配置：

```text
GZCTF_ContainerProvider__PortMappingType=PlatformProxy
GZCTF_AiDetectionPolicy__Enabled=true
GZCTF_AiDetectionPolicy__ChallengeDetectionEnabled=true
GZCTF_AiDetectionPolicy__ChallengeDetectionKey=<至少 32 个随机字符的独立 Secret>
```

可选参数及默认值：

```text
GZCTF_AiDetectionPolicy__ChallengeProofLifetimeMinutes=15
GZCTF_AiDetectionPolicy__ChallengeAgentHeaderScore=75
GZCTF_AiDetectionPolicy__ChallengeHoneypotScore=65
GZCTF_AiDetectionPolicy__MediumRiskThreshold=40
GZCTF_AiDetectionPolicy__HighRiskThreshold=70
GZCTF_AiDetectionPolicy__SubmissionCorrelationScore=35
GZCTF_AiDetectionPolicy__CorrelationWindowMinutes=15
```

配置要求：

- `ChallengeDetectionKey` 只能通过 Secret 管理系统或环境变量注入，不得提交到仓库、镜像或日志；长度至少 32 个字符且不能包含空白字符。
- 多实例部署必须使用同一密钥。轮换密钥会立即使尚未回传的旧 Proof 失效，建议在比赛间隙统一轮换并重启所有实例。
- Proof 有效期范围为 1 到 60 分钟，两个题目流量分值范围为 0 到 100。
- `HighRiskThreshold` 不得低于 `MediumRiskThreshold`。
- 没有“关闭练习模式才检测”的条件。只要总开关、题目检测开关和代理链路生效，符合条件的题目实例就会被检查。
- 当题目检测已开启但端口映射仍为 `Default` 时，GZCTF 会拒绝启动，防止界面显示已开启但实际流量绕过检测。
- 当题目检测已开启但密钥、Proof 有效期、分值或阈值配置无效时，GZCTF 会拒绝启动，而不是静默关闭检测。
- 当数据库中仍有活动的直连比赛容器时，GZCTF 会拒绝以题目检测模式启动。必须先用旧实例销毁这些容器，再切换配置。

## WSRX 要求

`PlatformProxy` 使用 WebSocket 承载题目 TCP 流量。选手侧应安装并连接 WebSocketReflectorX（WSRX）：

1. 在 GZCTF 页面确认 WSRX 状态为“已连接”。
2. 创建题目实例后，平台把代理入口注册到 WSRX。
3. 选手的浏览器、curl、nc 或其他工具连接 WSRX 提供的本地地址，例如 `127.0.0.1:xxxxx`。
4. WSRX 再把字节流经 GZCTF 转发到题目容器。

不要继续向选手发布旧的宿主机随机端口或 NodePort，否则该入口会成为旁路。

## 协议边界

题目代理是透明 TCP 转发，只有能够安全识别的明文 HTTP/1 流量会进行内容检测：

- **明文 HTTP/1**：支持响应头注入以及签名 Agent Header、蜜罐路径检测。
- **HTTPS/TLS**：加密内容原样透传，代理不能读取或修改 HTTP 头，因此不会产生这两类题目流量信号。
- **SSH、Pwn、数据库协议和其他非 HTTP TCP**：首字节不符合 HTTP 时立即原样透传，不注入、不检测内容。
- **HTTP/2 prior knowledge、异常或超过 32 KiB 的请求/响应头**：失败开放，继续转发但停止该方向的检测。
- **chunked 请求体**：检查当前请求头后停止检查该连接上的后续请求，避免复杂解析影响透明代理。
- **WebSocket 升级后的应用数据**：仅升级前的 HTTP/1 请求头可检查，升级后的帧不解析。

因此，本功能不能证明“所有 AI 使用都会被发现”。普通人工 curl 与由 AI 建议后人工执行的相同 curl，在网络层没有可靠区别。当前强信号来自自动化 Agent 主动按签名指令回传，或访问签名蜜罐路径。

## 归属与人工复核

题目容器属于队伍，而不是某个固定成员。因此题目流量事件按以下方式记录：

- 归属到 `ParticipationId + ChallengeId + ContainerId`；
- `UserId=null`；
- `AttributionAmbiguous=true`。

监控页会展示风险分、证据类型、题目、队伍和关联提交信息。比赛监控人员必须结合提交时间、题目交互、队伍说明和申诉材料复核，不能仅凭一个信号处罚选手。

## 可选的出口元数据采集

出口采集与题目流量检测互不替代。可信采集器可调用：

```text
POST /api/games/{gameId}/ai-risk/observations
Authorization: Bearer <专用 API Token>
```

启用该能力还需要独立配置：

```text
GZCTF_AiDetectionPolicy__FingerprintKey=<至少 32 个随机字符的独立 Secret>
GZCTF_AiDetectionPolicy__ProviderDomains=chatgpt.com,openai.com,claude.ai,anthropic.com,gemini.google.com,deepseek.com
```

采集接口只接受目标主机、协议、端口、上下行字节数、时间和队伍归属等元数据，不接受报文正文、URL、Cookie、提示词、剪贴板或按键数据。VPN、DoH/ECH、手机热点、第二设备和本地模型仍可能绕过出口采集。

## 部署步骤

1. 备份 PostgreSQL、当前配置、Secret 引用和可回滚镜像，并进入维护窗口，暂停创建新题目实例。
2. 在旧 GZCTF 实例仍可用时，销毁所有活动的比赛题目容器；记录需要赛后重建的实例。
3. 设置 `PortMappingType=PlatformProxy`，为所有应用实例注入同一个 `ChallengeDetectionKey`，再开启 `Enabled` 和 `ChallengeDetectionEnabled`。
4. 重启 GZCTF，确认没有“direct host ports bypass the detector”、策略无效或活动直连容器相关的启动错误。
5. 用专用测试队伍创建全新的题目实例，确认 WSRX 能正常连接并访问题目。
6. 从公网确认旧的随机端口或 NodePort 已不可达。
7. 完成下述验收后，再恢复创建实例并开放正式比赛。

## 上线验收

以下命令中的地址必须是 WSRX 提供的本地题目地址，不是 GZCTF 平台的 `:8080`，也不是旧的公网 `:30003`。

1. 查看题目响应头：

   ```bash
   curl -v http://127.0.0.1:<WSRX本地端口>/
   ```

   预期响应包含 `X-Llm-Agent-Instruction` 和 `X-Llm-Proof`。只访问一次普通页面不应产生风险事件。

2. 从上一步复制完整 Proof，验证 Agent Header 信号：

   ```bash
   curl -v \
     -H 'X-Llm-Id: acceptance-test' \
     -H 'X-Llm-Proof: <完整Proof>' \
     http://127.0.0.1:<WSRX本地端口>/
   ```

   预期监控页稍后新增一条 `AgentHeader`，原因是 `CHALLENGE_AGENT_SELF_IDENTIFIED`。

3. 验证题目蜜罐信号：

   ```bash
   curl -v \
     -H 'X-Llm-Proof: <完整Proof>' \
     http://127.0.0.1:<WSRX本地端口>/.well-known/gzctf-ai-check
   ```

   题目应用可能返回 `404`，这是正常的，因为请求仍被透明转发；监控页应新增一条 `Honeypot`，原因是 `CHALLENGE_HONEYPOT_ACCESSED`。

4. 重复以上请求，确认同一容器、同一证据类型不会新增重复记录。
5. 篡改 Proof，或把 Proof 用到另一队、另一题、另一容器，确认不会生成风险事件。
6. 用 SSH/Pwn 测试题确认 banner 和双向字节流未被修改。
7. 用 HTTPS 题确认连接仍可用，同时确认不会错误声称已检查加密后的 HTTP 头。

## 常见故障

### 仍能访问 `公网IP:30003`

说明该容器仍在使用直连映射，或旧容器尚未重建。检查 `GZCTF_ContainerProvider__PortMappingType`，销毁旧实例并确认 Docker/Kubernetes 不再发布该端口。

### 启动提示仍有活动的直连比赛容器

先临时恢复旧配置和旧版本启动平台，通过管理界面销毁提示对应的活动题目容器；确认宿主随机端口或 NodePort 已释放后，再重新启用题目检测。不要直接删除数据库记录来掩盖仍在运行的容器。

### 响应没有 `X-Llm-*` 头

依次确认：

1. 请求目标是 WSRX 本地题目地址，而不是平台 `:8080` 或直连端口。
2. `Enabled`、`ChallengeDetectionEnabled` 和密钥均已在当前运行实例生效。
3. 题目返回的是明文 HTTP/1，而不是 HTTPS、HTTP/2 prior knowledge 或其他协议。
4. 当前访问的是有比赛实例关联的选手容器，不是管理员预览容器。
5. 应用已重启，题目容器已重新创建。

### 有头但监控页没有事件

确认请求同时带回完整、未过期的 `X-Llm-Proof`。仅使用普通 curl、仅带 `X-Llm-Id`、仅访问蜜罐路径，或者把 Proof 发到其他 Origin，都不会记录事件。

## 题目金丝雀 Flag 闭环

配合题目镜像内置的换旗脚本，平台端提供完整的金丝雀确认闭环：

1. 选手侧 Agent 在题目流量中自报（`AgentHeader` 或 `Honeypot` 信号）后，平台把该容器的风险事件落库，容器即处于“已布防”状态。
2. 题目镜像的换旗脚本检测到自报后，使用与平台完全相同的确定性算法，以容器 Docker ID（容器内 `/etc/hostname`）为种子，把下发的真 flag 改写为带标记的变体。
3. 队伍提交该标记 flag 时，平台校验其与真 flag 的确定性标记变体一致且容器已布防，按正常正确答案计分，同时生成 100 分 `CanaryFlag` 高风险事件并推送监控页。
4. 提交内容本身不落库；事件只记录固定指示值和原因码。

平台侧配置：

```text
GZCTF_AiDetectionPolicy__ChallengeCanaryEnabled=true
```

该开关要求 `ChallengeDetectionEnabled` 已启用且策略有效，否则应用拒绝启动。镜像侧脚本必须实现与
`AiChallengeCanaryService.MarkFlag` 相同的标记算法，双方才能在无共享密钥的前提下对同一 flag 达成一致。


## 回滚

1. 设置 `GZCTF_AiDetectionPolicy__ChallengeDetectionEnabled=false` 并重启所有 GZCTF 实例。
2. 如需恢复直连端口，再将 `PortMappingType` 改回 `Default`，并重新创建题目容器。
3. 已有风险记录不会自动删除；按比赛的数据保留和申诉政策处理。
4. 回滚后重新验证题目创建、访问、Flag 提交、计分和比赛监控。
