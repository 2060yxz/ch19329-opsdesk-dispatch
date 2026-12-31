# OPS-9 派单台 —— 自动派单（.NET 8 + Blazor · 功能开发 · 专家）

一道**完整、可复现、可判分**的题包：初始 workspace（只有人工接单）+ 参考解 + 另一种正确写法 +
两个违规样例 + 黑盒判分器 + 来源与授权说明。

* **类型**：功能开发 · **技术栈**：.NET 8 + Blazor（服务端渲染）· **难度**：专家
* **环境**：只需 **.NET 8 SDK**；**零第三方 NuGet 包**、**完全离线**可还原可构建可判分
* **外部依赖**：仅仓内自带的派单源 mock 进程（`127.0.0.1`）

## 干净 clone 实测结果（2026-12-31，匿名 clone 后逐档复跑）

`git clone https://github.com/2060yxz/ch19329-opsdesk-dispatch.git` 后在本机实跑（Linux / .NET SDK 8.0.428 / Python 3 标准库）：

| 档 | 覆盖方式 | 结果 |
|---|---|---|
| 出厂基线 `env/` | 不覆盖 | **7/19**（红在 D1–D5/P1–P4/C1/C2/D5/N1，回归 R1–R6 全绿） |
| 参考解 `solution/ref/` | 覆盖 4 文件到 `env/src/OpsDesk/` | **19/19** |
| 变体 B `solution/variant-b/` | 覆盖 4 文件到 `env/src/OpsDesk/` | **19/19** |
| 半实现 `solution/broken-rule/` | 覆盖 4 文件到 `env/src/OpsDesk/` | **17/19**（红在 D2/D3） |
| 硬编码 `solution/hardcoded/` | 覆盖 4 文件到 `env/src/OpsDesk/` | **15/19**（红在 D2/D3/D5/N1） |

覆盖脚本：`python3 scripts/apply_reference.py`（参考解）、`python3 scripts/apply_variant.py`（变体 B）；两个违规样例为故意做错的实现，用同样方式覆盖即可复现判红。

## 30 秒上手

> **覆盖语义（重要，别踩）**：`solution/<档>/src/OpsDesk/` 里**只有被替换的 4 个源文件**
> （`Program.cs`、`Services/DispatchService.cs`、`Services/DispatchStore.cs`、`Components/Pages/Dispatch.razor`）。
> 正确用法是**把这 4 个文件覆盖到 `env/src/OpsDesk/` 的对应路径上**（保留 `env/` 里的
> `OpsDesk.csproj`、`Components/App.razor`、`Components/Routes.razor`、`Components/_Imports.razor`、
> `Services/FeedClient.cs`）——**不要整目录替换 `env/src/OpsDesk/`**，那样会丢工程文件导致构建失败。
> `scripts/apply_reference.py` / `scripts/apply_variant.py` 用的正是「覆盖到 env/」语义。

```bash
# 1) 造一个隔离的工作区，把初始 workspace 拷进去
mkdir -p /tmp/w && cp -r env /tmp/w/env

# 2) 判它（期望：出厂基线 8/19，红在全部新功能项上）
python3 scripts/verify.py --workspace /tmp/w

# 3) 看参考解怎么实现（期望：19/19 全绿）
python3 scripts/apply_reference.py      # 覆盖到 env/
python3 scripts/verify.py               # 19/19
python3 scripts/apply_reference.py --restore   # 还原
```

手动起环境（应用 `:5180`，派单源 `:5098`）：

```bash
./run.sh
curl -s -X POST http://127.0.0.1:5180/api/dispatch/auto
curl -s http://127.0.0.1:5098/stats
```

## 题包内容

| 路径 | 是什么 |
|---|---|
| `task.md` | 题面（8 节）：任务、新功能、派单规则、回归线、判分口径、目录 |
| `rubric.md` | 判分维表（7 维度）+ Blocking Criteria（19 项）+ 抗规避设计 |
| `env/` | **初始 workspace**（解题者改这里） |
| `env/src/OpsDesk/` | 派单台：.NET 8 + Blazor SSR，人工接单已实现、自动派单未实现 |
| `env/src/OpsFeed.Mock/` | 派单源 mock：独立进程，派单源侧自己记取数计数 |
| `env/docs/issue.md` | 工单原文（只给需求，不给实现方案） |
| `solution/ref/` | **参考解**（LINQ 链 + 锁内查占） |
| `solution/variant-b/` | **另一种正确写法**（分组 + 排序游标 + 不可变快照） |
| `solution/broken-rule/` | 违规样例：半实现（忽略「剩余容量最大」规则） |
| `solution/hardcoded/` | 违规样例：硬编码（不取数、返回写死结果） |
| `scripts/verify.py` | **判分器**：19 项黑盒判据 |
| `scripts/apply_reference.py` / `apply_variant.py` | 参考解 / 变体覆盖与还原 |
| `materials/sources-and-license.md` | 来源与授权说明（AC5） |
| `docs/verification-log.md` | 判分器实跑输出（基线 / 参考解 / 变体 / 两个违规样例） |

## 新功能（摘要，详见 `task.md`）

| 编号 | 需求 | 验收口径 |
|---|---|---|
| ISS-NEW-1 | `POST /api/dispatch/auto` 跑一轮派单 | 分配结果与判分器**独立复算**逐条一致 |
| ISS-NEW-2 | 派单规则（顺序 / 选谁 / 容量 / 两种未派原因） | 未派工单与原因码逐条一致 |
| ISS-NEW-3 | 页面 `/dispatch`：按钮 + 结果 + 与接口口径一致 | 页面明细与两个计数和接口一致 |
| ISS-NEW-4 | 并发安全 | 8 路并发无一单派两人、无坐席超容量 |
| ISS-NEW-5 | 一次性取数 | 派单源侧逐单取数计数 = 0、总取数 ≤ 4 |

## 判分器怎么判

* **只测黑盒**：HTTP 响应体与状态码、**派单源侧自己记的计数**、服务端渲染 HTML、并发后最终状态。
  不检查源码形状 → 换一种正确写法也过。
* **独立复算**：判分器自己按题面规则算一遍正确答案再比对——不是比「像不像参考解」。
* **抗规避**：换种子重跑（抓硬编码）、派单源侧计数（抓假取数与 N+1）、
  8 路并发（抓竞态）、重复调用（抓每轮重派）。
* **19 项全过才算过**，任一项不过即判不通过并打印原因。

## 实测

| 场景 | 结果 |
|---|---|
| 出厂基线 | **7/19**（红在 D1–D5 / P1–P4 / C1–C2 / N1） |
| 参考解 | **19/19** |
| 变体 B（另一种正确写法） | **19/19** |
| 半实现（忽略「剩余容量最大」） | **17/19**（红在 D2 D3） |
| 硬编码（不取数、返回写死结果） | **15/19**（红在 D2 D3 D5 N1） |

## 授权

全部代码与文档为本团队原创，不含真实生产数据、凭证、个人隐私或第三方内容；
授权范围与合规声明见 `materials/sources-and-license.md`。
