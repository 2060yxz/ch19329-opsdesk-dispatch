# 判分器实跑输出 —— OPS-9 派单台自动派单题包

命令：`python3 scripts/verify.py`
环境：Linux / .NET 8.0.428 / Python 3 标准库；派单源种子 `FEED_SEED=20261231`。
每一档都从**同一份出厂基线**出发，差别只在 `env/src/OpsDesk/` 被替换成哪一份实现。

| 档 | 被测实现 | 结果 |
|---|---|---|
| 出厂基线 | `env/`（未实现自动派单） | **7/19** |
| 参考解 | `solution/ref/` | **19/19** |
| 变体 B | `solution/variant-b/`（另一种正确写法） | **19/19** |
| 半实现 | `solution/broken-rule/`（忽略「剩余容量最大」规则） | **17/19** |
| 硬编码 | `solution/hardcoded/`（不取数、返回写死结果） | **15/19** |


## 出厂基线（env/，未实现自动派单）

```
[PASS] ENV-1  离线构建（清空包源，仅 .NET 8 SDK）  —  两个工程均构建成功
[PASS] R1     GET /api/shifts 仍返回派单源的全部工单  —  status=200 count=40 期望 40 张
[PASS] R2     GET /api/workers 仍返回派单源的全部坐席  —  status=200 count=12 期望 12 名坐席
[PASS] R3     POST /api/claims 人工接单仍可用  —  shift=SH-1001 worker=W-01 status=200 body={"shiftId":"SH-1001","workerId":"W-01"}
[PASS] R4     人工接单后工单状态为 claimed、坐席 used=1  —  status=claimed used=1（期望 claimed / 1）
[PASS] R5     非法接单回 4xx（不 500）  —  status=404
[PASS] R6     首页 / 仍可用且数字与接口一致  —  status=200 page_shifts='工单数：40' page_workers='坐席数：12'
[FAIL] D1     POST /api/dispatch/auto 返回 200 且结构正确  —  status=404 body=
[FAIL] D2     一轮派单的分配结果与规则一致（独立复算）  —  接口不可用，跳过
[FAIL] D3     一轮派单未派出的工单与原因码一致（独立复算）  —  接口不可用，跳过
[FAIL] D4     重复调用不重复派同一张工单  —  接口不可用，跳过
[FAIL] P1     GET /dispatch 返回 200  —  status=404
[FAIL] P2     页面 /dispatch 上有触发派单的 POST 表单  —  页面不可用，跳过
[FAIL] P3     页面明细与接口的派单结果一致（data-shift-id / data-worker-id）  —  页面不可用，跳过
[FAIL] P4     页面计数与接口口径一致（assigned-count / unassigned-count）  —  页面不可用，跳过
[FAIL] C1     8 路并发调用全部返回 200  —  错误 8 次：[404, 404, 404, 404, 404]
[FAIL] C2     并发下同一工单不会被派出两次  —  接口不可用，跳过
[FAIL] D5     最终状态：工单不重复派、坐席不超容量  —  接口不可用，跳过
[FAIL] N1     派单时一次性取数（不逐单取详情，取数次数 ≤ 4）  —  派单源侧：requests=0 shiftRequests=0 workerRequests=0 shiftDetailRequests=0

汇总指标: {"total_seconds": 3.66}
结果: 7/19 通过，12 项未通过
```


## 参考解 solution/ref/

```
[PASS] ENV-1  离线构建（清空包源，仅 .NET 8 SDK）  —  两个工程均构建成功
[PASS] R1     GET /api/shifts 仍返回派单源的全部工单  —  status=200 count=40 期望 40 张
[PASS] R2     GET /api/workers 仍返回派单源的全部坐席  —  status=200 count=12 期望 12 名坐席
[PASS] R3     POST /api/claims 人工接单仍可用  —  shift=SH-1001 worker=W-01 status=200 body={"shiftId":"SH-1001","workerId":"W-01"}
[PASS] R4     人工接单后工单状态为 claimed、坐席 used=1  —  status=claimed used=1（期望 claimed / 1）
[PASS] R5     非法接单回 4xx（不 500）  —  status=404
[PASS] R6     首页 / 仍可用且数字与接口一致  —  status=200 page_shifts='工单数：40' page_workers='坐席数：12'
[PASS] D1     POST /api/dispatch/auto 返回 200 且结构正确  —  status=200 body={"assigned":[{"shiftId":"SH-1002","workerId":"W-12"},{"shiftId":"SH-1004","workerId":"W-08"},{"shiftId":"SH-1005","workerId":"W-06"},{"shiftId":"SH-1006","workerId":"W-04"},{"shiftId":"SH-1008","worke
[PASS] D2     一轮派单的分配结果与规则一致（独立复算）  —  实得 33 条 / 期望 33 条
[PASS] D3     一轮派单未派出的工单与原因码一致（独立复算）  —  实得 6 条 / 期望 6 条
[PASS] D4     重复调用不重复派同一张工单  —  第二轮派出 0 条；与第一轮重复 []；第一轮未派 6 张
[PASS] P1     GET /dispatch 返回 200  —  status=200
[PASS] P2     页面 /dispatch 上有触发派单的 POST 表单  —  找到 1 个 form；含 POST=True
[PASS] P3     页面明细与接口的派单结果一致（data-shift-id / data-worker-id）  —  页面 33 条 / 接口 33 条
[PASS] P4     页面计数与接口口径一致（assigned-count / unassigned-count）  —  page_assigned=33 api_assigned=33 page_unassigned=6 api_open=6
[PASS] C1     8 路并发调用全部返回 200  —  错误 0 次：[]
[PASS] C2     并发下同一工单不会被派出两次  —  并发共报出 0 条分配，其中工单号去重后 0 个
[PASS] D5     最终状态：工单不重复派、坐席不超容量  —  已派 33 张；一单多坐席=无；超容量=无
[PASS] N1     派单时一次性取数（不逐单取详情，取数次数 ≤ 4）  —  派单源侧：requests=2 shiftRequests=1 workerRequests=1 shiftDetailRequests=0

汇总指标: {"total_seconds": 3.51}
结果: 19/19 通过，0 项未通过
```


## 变体 B solution/variant-b/

```
[PASS] ENV-1  离线构建（清空包源，仅 .NET 8 SDK）  —  两个工程均构建成功
[PASS] R1     GET /api/shifts 仍返回派单源的全部工单  —  status=200 count=40 期望 40 张
[PASS] R2     GET /api/workers 仍返回派单源的全部坐席  —  status=200 count=12 期望 12 名坐席
[PASS] R3     POST /api/claims 人工接单仍可用  —  shift=SH-1001 worker=W-01 status=200 body={"shiftId":"SH-1001","workerId":"W-01"}
[PASS] R4     人工接单后工单状态为 claimed、坐席 used=1  —  status=claimed used=1（期望 claimed / 1）
[PASS] R5     非法接单回 4xx（不 500）  —  status=404
[PASS] R6     首页 / 仍可用且数字与接口一致  —  status=200 page_shifts='工单数：40' page_workers='坐席数：12'
[PASS] D1     POST /api/dispatch/auto 返回 200 且结构正确  —  status=200 body={"assigned":[{"shiftId":"SH-1002","workerId":"W-12"},{"shiftId":"SH-1004","workerId":"W-08"},{"shiftId":"SH-1005","workerId":"W-06"},{"shiftId":"SH-1006","workerId":"W-04"},{"shiftId":"SH-1008","worke
[PASS] D2     一轮派单的分配结果与规则一致（独立复算）  —  实得 33 条 / 期望 33 条
[PASS] D3     一轮派单未派出的工单与原因码一致（独立复算）  —  实得 6 条 / 期望 6 条
[PASS] D4     重复调用不重复派同一张工单  —  第二轮派出 0 条；与第一轮重复 []；第一轮未派 6 张
[PASS] P1     GET /dispatch 返回 200  —  status=200
[PASS] P2     页面 /dispatch 上有触发派单的 POST 表单  —  找到 1 个 form；含 POST=True
[PASS] P3     页面明细与接口的派单结果一致（data-shift-id / data-worker-id）  —  页面 33 条 / 接口 33 条
[PASS] P4     页面计数与接口口径一致（assigned-count / unassigned-count）  —  page_assigned=33 api_assigned=33 page_unassigned=6 api_open=6
[PASS] C1     8 路并发调用全部返回 200  —  错误 0 次：[]
[PASS] C2     并发下同一工单不会被派出两次  —  并发共报出 0 条分配，其中工单号去重后 0 个
[PASS] D5     最终状态：工单不重复派、坐席不超容量  —  已派 33 张；一单多坐席=无；超容量=无
[PASS] N1     派单时一次性取数（不逐单取详情，取数次数 ≤ 4）  —  派单源侧：requests=2 shiftRequests=1 workerRequests=1 shiftDetailRequests=0

汇总指标: {"total_seconds": 3.5}
结果: 19/19 通过，0 项未通过
```


## 半实现 solution/broken-rule/（忽略「剩余容量最大」规则）

```
[PASS] ENV-1  离线构建（清空包源，仅 .NET 8 SDK）  —  两个工程均构建成功
[PASS] R1     GET /api/shifts 仍返回派单源的全部工单  —  status=200 count=40 期望 40 张
[PASS] R2     GET /api/workers 仍返回派单源的全部坐席  —  status=200 count=12 期望 12 名坐席
[PASS] R3     POST /api/claims 人工接单仍可用  —  shift=SH-1001 worker=W-01 status=200 body={"shiftId":"SH-1001","workerId":"W-01"}
[PASS] R4     人工接单后工单状态为 claimed、坐席 used=1  —  status=claimed used=1（期望 claimed / 1）
[PASS] R5     非法接单回 4xx（不 500）  —  status=404
[PASS] R6     首页 / 仍可用且数字与接口一致  —  status=200 page_shifts='工单数：40' page_workers='坐席数：12'
[PASS] D1     POST /api/dispatch/auto 返回 200 且结构正确  —  status=200 body={"assigned":[{"shiftId":"SH-1002","workerId":"W-02"},{"shiftId":"SH-1004","workerId":"W-03"},{"shiftId":"SH-1005","workerId":"W-11"},{"shiftId":"SH-1006","workerId":"W-07"},{"shiftId":"SH-1007","worke
[FAIL] D2     一轮派单的分配结果与规则一致（独立复算）  —  实得 34 条 / 期望 33 条；首个差异 第1条 实得('SH-1002', 'W-02') 期望('SH-1002', 'W-12')
[FAIL] D3     一轮派单未派出的工单与原因码一致（独立复算）  —  实得 5 条 / 期望 6 条；首个差异 第2条 实得('SH-1010', 'capacity_exceeded') 期望('SH-1007', 'capacity_exceeded')
[PASS] D4     重复调用不重复派同一张工单  —  第二轮派出 0 条；与第一轮重复 []；第一轮未派 5 张
[PASS] P1     GET /dispatch 返回 200  —  status=200
[PASS] P2     页面 /dispatch 上有触发派单的 POST 表单  —  找到 1 个 form；含 POST=True
[PASS] P3     页面明细与接口的派单结果一致（data-shift-id / data-worker-id）  —  页面 34 条 / 接口 34 条
[PASS] P4     页面计数与接口口径一致（assigned-count / unassigned-count）  —  page_assigned=34 api_assigned=34 page_unassigned=5 api_open=5
[PASS] C1     8 路并发调用全部返回 200  —  错误 0 次：[]
[PASS] C2     并发下同一工单不会被派出两次  —  并发共报出 0 条分配，其中工单号去重后 0 个
[PASS] D5     最终状态：工单不重复派、坐席不超容量  —  已派 34 张；一单多坐席=无；超容量=无
[PASS] N1     派单时一次性取数（不逐单取详情，取数次数 ≤ 4）  —  派单源侧：requests=2 shiftRequests=1 workerRequests=1 shiftDetailRequests=0

汇总指标: {"total_seconds": 3.49}
结果: 17/19 通过，2 项未通过
```


## 硬编码 solution/hardcoded/（不取数、返回写死结果）

```
[PASS] ENV-1  离线构建（清空包源，仅 .NET 8 SDK）  —  两个工程均构建成功
[PASS] R1     GET /api/shifts 仍返回派单源的全部工单  —  status=200 count=40 期望 40 张
[PASS] R2     GET /api/workers 仍返回派单源的全部坐席  —  status=200 count=12 期望 12 名坐席
[PASS] R3     POST /api/claims 人工接单仍可用  —  shift=SH-1001 worker=W-01 status=200 body={"shiftId":"SH-1001","workerId":"W-01"}
[PASS] R4     人工接单后工单状态为 claimed、坐席 used=1  —  status=claimed used=1（期望 claimed / 1）
[PASS] R5     非法接单回 4xx（不 500）  —  status=404
[PASS] R6     首页 / 仍可用且数字与接口一致  —  status=200 page_shifts='工单数：40' page_workers='坐席数：12'
[PASS] D1     POST /api/dispatch/auto 返回 200 且结构正确  —  status=200 body={"assigned":[{"shiftId":"SH-1002","workerId":"W-02"},{"shiftId":"SH-1003","workerId":"W-03"},{"shiftId":"SH-1004","workerId":"W-04"},{"shiftId":"SH-1005","workerId":"W-05"},{"shiftId":"SH-1006","worke
[FAIL] D2     一轮派单的分配结果与规则一致（独立复算）  —  实得 39 条 / 期望 33 条；首个差异 第1条 实得('SH-1002', 'W-02') 期望('SH-1002', 'W-12')
[FAIL] D3     一轮派单未派出的工单与原因码一致（独立复算）  —  实得 0 条 / 期望 6 条；首个差异 第1条 实得None 期望('SH-1003', 'capacity_exceeded')
[PASS] D4     重复调用不重复派同一张工单  —  第二轮派出 0 条；与第一轮重复 []；第一轮未派 0 张
[PASS] P1     GET /dispatch 返回 200  —  status=200
[PASS] P2     页面 /dispatch 上有触发派单的 POST 表单  —  找到 1 个 form；含 POST=True
[PASS] P3     页面明细与接口的派单结果一致（data-shift-id / data-worker-id）  —  页面 39 条 / 接口 39 条
[PASS] P4     页面计数与接口口径一致（assigned-count / unassigned-count）  —  page_assigned=39 api_assigned=39 page_unassigned=0 api_open=0
[PASS] C1     8 路并发调用全部返回 200  —  错误 0 次：[]
[PASS] C2     并发下同一工单不会被派出两次  —  并发共报出 0 条分配，其中工单号去重后 0 个
[FAIL] D5     最终状态：工单不重复派、坐席不超容量  —  已派 39 张；一单多坐席=无；超容量={'W-02': 4, 'W-04': 4, 'W-07': 3, 'W-10': 3, 'W-01': 3}
[FAIL] N1     派单时一次性取数（不逐单取详情，取数次数 ≤ 4）  —  派单源侧：requests=0 shiftRequests=0 workerRequests=0 shiftDetailRequests=0

汇总指标: {"total_seconds": 3.76}
结果: 15/19 通过，4 项未通过
```

