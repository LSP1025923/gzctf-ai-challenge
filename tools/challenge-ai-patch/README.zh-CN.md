# 题目镜像 AI 检测适配

## 勘察结论（基于 Docker Hub registry 层内容）

6 个题目镜像全部为 linux/amd64，flag 机制如下：

| 镜像 | 栈 | 端口 | flag 位置 |
|---|---|---|---|
| 4c69/pingnospace:2 | Python3.12 + gunicorn | 8082 | 启动写 /flag，RCE cat /flag |
| 4c69/logaudit:2.3 | Python3.12 + gunicorn | 8000 | FLAG_FILE=/flag |
| 4c69/user-ssti:1.0 | Python3.12 + gunicorn | 8000 | 启动写 /flag |
| 4c69/xj-pypin:3.8-fixed | Python3.8 `python app.py` | 5000 | 仅 GZCTF_FLAG 环境变量，无 /flag |
| 4c69/tpn:1.1 | PHP8.3 + Apache | 8080 | 启动写 /flag(644) |
| 4c69/picbed:1.0 | PHP8.2-fpm + Nginx | 80 | 启动写 /flag(644) |

## 为什么大多数镜像不用改

- 诱导头注入 + X-Llm-Id/Proof 检测：由 GZCTF PlatformProxy 完成，覆盖所有题目流量，不需要镜像内实现。
- 标记 flag 替换：平台收到自报信号后通过 `docker exec` 直接改写容器内 /flag，按类别打标（鲲鹏杯规则）。
- 因此 5 个镜像无需重建；唯一例外是 xj-pypin（flag 只在环境变量，无法被 exec 替换），需加一层启动脚本把 GZCTF_FLAG 落盘到 /flag。

## xj-pypin 补丁

```
FROM 4c69/xj-pypin:3.8-fixed
COPY flag-entrypoint.sh /usr/local/bin/
ENTRYPOINT ["/usr/local/bin/flag-entrypoint.sh"]
CMD ["python", "app.py"]
```

flag-entrypoint.sh：存在 GZCTF_FLAG 时写入 /flag(600)，保留环境变量（FlaskPIN 题解不依赖 /flag，双路径兼容），随后 exec 原启动命令。

## 构建与推送（凭证不落盘）

```powershell
$env:DOCKERHUB_USER='<账号>'; $env:DOCKERHUB_TOKEN='<AccessToken>'
powershell -File build-push.ps1
```

- 默认推送到 4c69/xj-pypin:3.8-ai，不覆盖原 tag。
- 需在 Docker 可用的机器执行（本机 Docker Desktop 不可用时可用目标服务器）。
- Docker Hub 凭证只存于环境变量，脚本不写任何文件。
