# 动态容器多端口支持

> 文档版本：2026-11-28

GZ::CTF 原生只支持每个动态容器暴露**一个**端口（`Challenge.ExposePort`）。本二开版本增加了
多端口支持：一个题目容器可以同时发布多个 TCP 端口，选手在题目详情页会看到每个端口各自的入口，
平台代理（`PlatformProxy` / WSRX）也支持按端口转发。

## 行为概览

| 场景 | 单端口（原有行为） | 多端口（新增） |
|---|---|---|
| 参数 | `ExposePort = 8080` | `ExposePort = 8080` + `ExposePorts = [9090, 3306]` |
| Docker 发布 | 仅 8080 | 8080、9090、3306 各自映射到随机宿主端口 |
| Kubernetes | 单个 ServicePort | 多个 containerPort / ServicePort（`primary`、`port-9090`…） |
| 代理模式 | `/api/proxy/{containerId}` | `/api/proxy/{containerId}/{port}` |
| 选手端展示 | 一个入口输入框 | 每个端口一个入口输入框 |

`ExposePort` 始终是**主端口**，在多端口列表中排第一，用于向后兼容（旧客户端、旧链接、单端口逻辑
都继续工作）。`ExposePorts` 只填写**附加端口**，不需要重复主端口（重复也会被去重）。

## 数据模型

| 位置 | 字段 | 说明 |
|---|---|---|
| `Challenge` | `ExposePort`（保留） | 主端口 |
| `Challenge` | `ExposePorts`（新增） | 附加端口列表，JSON 文本列 |
| `ContainerConfig` | `ExposedPorts`（新增） | 传给容器管理器的全部端口 |
| `Container` | `PortMappings`（新增） | 实际发布结果：`[{"Port":8080,"PublicPort":32768}, …]` |
| `Container` | `Entries`（计算属性） | 每个端口的对外入口列表 |
| `ClientFlagContext` | `InstanceEntries`（新增） | 下发给前端的入口列表 |

数据库迁移：`AddMultiPortSupport`，为 `GameChallenges`、`ExerciseChallenges` 增加 `ExposePorts`
（text），为 `Containers` 增加 `PortMappings`（text）。升级时自动执行。

## 管理端配置

在「比赛 → 题目 → 编辑」页面的 **服务端口** 输入框下方新增 **附加端口** 输入框：

- 逗号、分号或空格分隔，例如 `9090, 3306`；
- 留空表示仅暴露主端口（与旧版本一致）；
- 非法值（非数字、越界 1–65535）会被忽略，重复端口自动去重。

保存后需要**销毁并重新创建**题目容器，新端口才会生效（端口在容器创建时一次性发布）。

也可以通过 API 直接设置：

```http
PUT /api/edit/Games/{gameId}/Challenges/{challengeId}
Content-Type: application/json

{
  "containerImage": "example/challenge:1.0",
  "exposePort": 8080,
  "exposePorts": [9090, 3306]
}
```

## 选手端展示

题目详情页的实例入口区域在检测到多个入口时，会按端口渲染多个输入框：

```text
实例入口（端口 8080）  172.17.0.5:32768   [复制] [打开]
实例入口（端口 9090）  172.17.0.5:32769   [复制] [打开]
```

`PlatformProxy` 模式下每个框同样会单独注册 WSRX 隧道（`/api/proxy/{containerId}/{port}`），
`label` 使用端口号区分。

## 代理与安全边界

- 代理路由新增 `GET /api/proxy/{id}/{port}`（选手）与 `/api/proxy/noinst/{id}/{port}`（管理员预览）。
- **只有题目声明过的端口才允许代理**：后端校验目标端口必须在该容器的 `PortMappings` 中
  （或等于题目 `ExposePort` / 属于 `ExposePorts`），否则返回 404。这样选手无法借助平台代理访问
  容器内未声明的端口（例如数据库、管理面板）。
- 端口校验基于数据库中的发布结果，与容器实际监听的端口一致；不会放宽网络隔离。
- 流量捕获与 AI 风险检测按连接工作在任意端口上，不需要额外配置。

## Kubernetes 注意事项

Kubernetes 的 Service 端口名必须唯一且为 RFC 1123 标签，平台按以下规则命名：

- 主端口：`primary`
- 附加端口：`port-{port}`，例如 `port-9090`

`NodePort` 模式下每个端口都会分配一个 NodePort。若集群限制 NodePort 数量，请相应调整。

## 验收步骤

1. 准备一个监听多个端口的镜像，例如用 nginx 同时监听 8080 与 9090；
2. 新建动态容器题目，`服务端口 = 8080`，`附加端口 = 9090`；
3. 创建实例（或管理端「创建测试容器」），确认返回的 `entries` 含两条记录：
   ```json
   {"entries":[{"port":8080,"entry":"172.17.0.5:32768"},{"port":9090,"entry":"172.17.0.5:32769"}]}
   ```
4. 分别访问两个宿主端口，确认返回各自服务的内容；
5. `docker port <container>` 应显示两个端口映射；
6. 数据库 `Containers.PortMappings` 应保存两条记录；
7. 代理模式（`PlatformProxy`）下确认 WSRX 为两个端口各注册一条隧道，且访问未声明端口返回 404。

## 已知限制

- 端口数量没有硬上限，但每个端口都会占用一个宿主端口 / NodePort，请按环境容量控制（建议 ≤ 5）。
- 端口在容器创建时固定，修改题目端口配置后必须重建容器。
- 目前只支持 TCP；UDP 端口不在本实现范围内。
- 端口不参与计分或校验逻辑，仅影响网络可达性。
