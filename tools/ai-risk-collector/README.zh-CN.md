# GZCTF AI 风险代理采集器

该工具用于公网远程测试的最小闭环：选手主动连接带独立账号的 Squid
代理，Squid 只为已配置 AI 域名写入成功的 HTTPS `CONNECT` 元数据，采集器再将
时间、域名、端口和字节数上报给 GZCTF。它不进行 TLS 解密，也不接收或保存 URL
路径、提示词、Cookie、请求正文和响应正文。

## 安全边界

- 代理只绑定宿主机 `127.0.0.1:3128`，应通过 SSH 隧道使用，不要直接暴露到公网。
- 每位测试者使用独立代理账号。账号映射到 `participationId`；只有能可靠定位成员时
  才填写 `userId`。
- 该方案无法发现手机、第二设备、未经过代理的浏览器、VPN 分流、本地模型以及部分
  IDE 插件，只能形成供人工复核的风险信号。
- `secrets/`、`runtime/` 和真实 `config.json` 不应提交到版本库或发送给选手。

## 准备

在 Linux GZCTF 主机上进入本目录，创建运行目录：

```bash
install -d -m 750 -o 13 -g 13 runtime/squid-log
install -d -m 750 -o 65532 -g 13 runtime/collector
install -d -m 700 secrets
install -m 600 /dev/null secrets/collector.env
install -m 640 -o root -g 13 /dev/null secrets/squid.passwd
install -m 640 -o root -g 13 config.example.json config.json
```

在 GZCTF 管理端生成一个有过期时间的专用 API Token，将其只写入
`secrets/collector.env`：

```text
GZCTF_API_TOKEN=<专用 Token>
```

使用交互式 `htpasswd` 创建代理账号，避免密码进入 shell 历史：

```bash
htpasswd -B secrets/squid.passwd player-001
```

编辑 `config.json`，让同名代理账号映射到真实比赛和参赛记录。团队共享账号应使用：

```json
{
  "gameId": 1,
  "participationId": 42,
  "userId": null,
  "attributionAmbiguous": true
}
```

个人账号可填写该队成员的用户 UUID，并把 `attributionAmbiguous` 设为 `false`。

## 启动与验证

```bash
docker compose -f compose.example.yml build
docker compose -f compose.example.yml up -d
docker compose -f compose.example.yml ps
docker logs --tail 100 gzctf-ai-collector
```

客户端建立 SSH 本地转发后，将 HTTPS 代理设置为 `127.0.0.1:3128`，并使用分配的
代理账号登录。GZCTF 当前使用 HTTP 时，应把平台地址加入“不使用代理”列表。

验证时访问一个配置的 AI 域名；采集器日志应出现 `log_scanned` 和
`batch_processed` 计数，但不会输出用户名、目标域名、Token 或响应正文。监控端在
对应比赛的“AI 风险”页看到待复核事件。首次正确提交若发生在事件之后默认 15 分钟
内，风险会自动关联到题目。

## 状态与故障处理

`runtime/collector/state.db` 同时保存日志断点和待上报队列：

- `pending` 表示等待首次上报或退避重试；
- 连续失败达到 `maxAttempts` 后转为 `dead`，不会自动删除；
- 同一日志记录使用稳定事件 ID，网络超时后的重复上报由 GZCTF 幂等处理；
- 日志截断或轮转时会比较游标前内容摘要，避免从错误偏移继续读取。

不要删除状态数据库来处理普通故障。先修复 Token、映射或网络，再安全恢复死信：

```bash
docker compose -f compose.example.yml stop collector
docker compose -f compose.example.yml run --rm collector --requeue-dead
docker compose -f compose.example.yml start collector
```

Squid 已设置 `logfile_rotate 0`。不要在容器运行时用外部 `logrotate` 移动或
`copytruncate` 该日志，否则轮转瞬间仍可能遗漏尚未读取的末尾。需要归档时同时停止
Squid 和采集器，归档并清空日志后再启动；采集器会检测截断并从头读取新日志。

## 测试

采集器只依赖 Python 标准库：

```bash
python -m unittest discover -s tests -v
```
