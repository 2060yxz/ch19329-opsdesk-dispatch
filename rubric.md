# 判分维表 —— OPS-9 派单台自动派单（.NET 8 + Blazor · 功能开发 · 专家）

判分器：`scripts/verify.py`（19 项，全过才算通过）。本表说明每项对应买家验收标准的哪一条、
以及为什么这么判。**判分器只测黑盒行为，不检查源码形状**。

## 一、维度与权重

| 维度 | 权重 | 判据 | 对应判分项 |
|---|---|---|---|
| D1 回归（已有功能不坏） | 20 | 工单/坐席列表、人工接单、首页、4xx 一条不坏 | R1 R2 R3 R4 R5 R6 |
| D2 功能正确性（派单规则） | 35 | 分配结果与未派原因码，与判分器独立复算逐条一致 | D1 D2 D3 |
| D3 状态与幂等 | 15 | 重复调用不重复派；最终状态一单一人、不超容量 | D4 D5 |
| D4 并发正确性 | 15 | 8 路并发：全部 200、无工单被派两次 | C1 C2 |
| D5 交互（页面 ↔ 接口） | 10 | 派单页有 POST 触发、明细与两个计数和接口口径一致 | P1 P2 P3 P4 |
| D6 性能与取数纪律 | 5 | 一次性取数，不逐单取详情 | N1 |
| D7 可复现性 | — | 仅 .NET 8 SDK、离线、清空包源即可构建运行 | ENV-1 |

## 二、Blocking Criteria（任一不过即判不通过）

| ID | 判据 | 怎么测 | 出厂基线 | 参考解 | 变体 B |
|---|---|---|---|---|---|
| ENV-1 | 离线可构建（空 NuGet 缓存目录 + 清空包源） | `dotnet build` 两个工程 | PASS | PASS | PASS |
| R1 | `GET /api/shifts` 返回 40 张工单，号/技能/优先级一字不差 | HTTP 响应体 | PASS | PASS | PASS |
| R2 | `GET /api/workers` 返回 12 名坐席，号/技能/容量一字不差 | HTTP 响应体 | PASS | PASS | PASS |
| R3 | `POST /api/claims` 人工接单仍可用 | HTTP 状态码 | PASS | PASS | PASS |
| R4 | 接单后 `status=claimed`、`used=1` | HTTP 响应体 | PASS | PASS | PASS |
| R5 | 非法接单回 4xx（不 500） | HTTP 状态码 | PASS | PASS | PASS |
| R6 | 首页 `/` 可用且数字与接口一致 | SSR HTML | PASS | PASS | PASS |
| D1 | `POST /api/dispatch/auto` 返回 200 且结构正确 | HTTP 响应体 | **FAIL**（404） | PASS | PASS |
| D2 | 一轮派单的**分配结果**与判分器独立复算逐条一致 | 复算比对 | **FAIL** | PASS | PASS |
| D3 | 一轮派单的**未派工单与原因码**与独立复算逐条一致 | 复算比对 | **FAIL** | PASS | PASS |
| D4 | 重复调用不重复派同一张工单 | HTTP 响应体 | **FAIL** | PASS | PASS |
| D5 | 最终状态：每张工单只派一人、坐席不超容量 | HTTP 响应体 | **FAIL** | PASS | PASS |
| P1 | `GET /dispatch` 返回 200 | HTTP 状态码 | **FAIL**（404） | PASS | PASS |
| P2 | 页面有触发派单的 POST 表单 | SSR HTML | **FAIL** | PASS | PASS |
| P3 | 页面明细与接口的派单结果一致 | SSR HTML | **FAIL** | PASS | PASS |
| P4 | 页面两个计数与接口口径一致 | SSR HTML | **FAIL** | PASS | PASS |
| C1 | 8 路并发调用全部返回 200 | HTTP 状态码 | **FAIL** | PASS | PASS |
| C2 | 并发下同一工单不会被派出两次 | 并发响应汇总 | **FAIL** | PASS | PASS |
| N1 | 派单时一次性取数（逐单取数计数=0，总取数 ≤4） | 派单源侧计数 | **FAIL**（requests=0） | PASS（requests=2） | PASS（requests=2） |

**出厂基线实测 7/19（红在全部新功能项）；参考解实测 19/19；变体 B 实测 19/19。**

## 三、为什么这样判（抗规避设计）

| 规避手法 | 抓法 | 判分项 |
|---|---|---|
| 写死一份工单表/坐席表/分配结果 | 判分器可换 `FEED_SEED` 重跑，写死值必错 | D2 D3 N1 |
| 假装取过派单源（本地造数） | 派单源侧 `requests=0` | N1 |
| 逐工单取详情（N+1） | 派单源侧 `shiftDetailRequests>0` 或总取数 >4 | N1 |
| 忽略「剩余容量最大」，只挑工号最小的 | 分配结果与独立复算不符 | D2 D3 |
| 只查不原子占（先查后占，中间有窗口） | 8 路并发下同一工单被派两次 / 坐席超容量 | C1 C2 D5 |
| 每轮都从头再派一遍 | 重复调用时又派出第一轮已派出的工单 | D4 |
| 页面自己算一套数字 | 页面明细与计数和接口口径不符 | P3 P4 |

实测两个违规样例（`solution/broken-rule/`、`solution/hardcoded/`）：

| 样例 | 实测 | 红在 |
|---|---|---|
| 半实现（忽略「剩余容量最大」规则） | **17/19** | D2 D3 |
| 硬编码（不取数、返回写死结果） | **15/19** | D2 D3 D5 N1 |

## 四、判分器读到的量（全部来自被测系统自己）

* HTTP 响应体与状态码（应用侧）；
* 派单源 mock 自己记的 `requests` / `shiftRequests` / `workerRequests` / `shiftDetailRequests`（派单源侧）；
* 服务端渲染 HTML（页面侧）；
* 并发结束后的最终状态（应用侧 `/api/shifts` 与 `/api/workers`）。

判分器**不读取也不评判解题者的源码文本**；`solution/` 下四个目录仅供买家复核，不参与判分。

## 五、边界

* 判分器需要 .NET 8 SDK；本机路径可用 `--dotnet` 或环境变量 `DOTNET_BIN` 指定。
* 判分器用两个随机本地端口起进程组，结束即回收。
* 复算用的派单源种子固定为 `20261231`（可用环境变量 `VERIFY_SEED` 改）。
  换一个种子，期望值随之改变——写死答案必挂。
