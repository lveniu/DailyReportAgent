#!/usr/bin/env python3
"""Teambition 连通性诊断脚本 — 每一步打印完整请求与响应原文。

用法：
  1. 填写下面四个凭证（与日报工具设置页里填的完全一致，逐字符复制）
  2. python tb_diag.py
  3. 把全部输出贴给 AI 分析

诊断顺序：
  [1] appToken 换取        -> 验证 AppId/AppSecret
  [2] 项目任务查询(1条)     -> 验证 TenantId/ProjectId/应用安装状态
  [3] 项目成员列表          -> 验证人名->executorId 链路
  [4] 按 uniqueId q 搜索    -> 验证工单搜索
  [5] 按执行人 TQL 查询     -> 验证按人过滤（需要 [3] 成功）
"""

import json
import sys
import urllib.request
import urllib.parse
import urllib.error

# ======= 填这里（与日报工具设置页完全一致） =======
APP_ID = ""
APP_SECRET = ""
PROJECT_ID = ""
TENANT_ID = ""
# 可选：你在 tb 的显示名（用于第[3]步匹配）和一个真实工单号数字部分
MEMBER_NAME = ""      # 例如 余涛源
UNIQUE_ID = "872"     # 例如 YSMW-872 填 872
# ================================================

BASE = "https://open.teambition.com/api"

try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass


def show(tag, url, code, body):
    print(f"\n--- [{tag}] {url}")
    print(f"    HTTP {code}")
    print(f"    {body[:800]}")


def request(tag, method, path, params=None, payload=None, token=None, quiet=False):
    url = BASE + path
    if params:
        url += "?" + urllib.parse.urlencode(params)
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
        headers["X-Tenant-Id"] = TENANT_ID
        headers["X-Tenant-Type"] = "organization"
    data = json.dumps(payload).encode() if payload is not None else None
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        resp = urllib.request.urlopen(req, timeout=20)
        body = resp.read().decode("utf-8", "replace")
        if not quiet:
            show(tag, url, resp.status, body)
        return resp.status, body
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", "replace")
        show(tag, url, e.code, body)   # 错误始终打印
        return e.code, body
    except Exception as e:
        print(f"\n--- [{tag}] {url}\n    网络失败: {type(e).__name__}: {e}")
        return 0, ""


def biz_error(body):
    """tb 把业务错误藏在 HTTP 200 里：{"code":403,"errorCode":"00003",...,"result":null}。
    返回 (code, message)；正常时返回 (200, None)。"""
    try:
        obj = json.loads(body)
    except Exception:
        return 200, None
    if isinstance(obj, dict) and isinstance(obj.get("code"), int) and obj["code"] != 200:
        return obj["code"], obj.get("errorMessage") or obj.get("errorCode") or "unknown"
    return 200, None


def result_list(body):
    """安全取 result 数组（业务错误时 result 为 null）。"""
    try:
        r = json.loads(body).get("result")
    except Exception:
        return []
    return r if isinstance(r, list) else []


def main():
    if not all([APP_ID, APP_SECRET, PROJECT_ID, TENANT_ID]):
        print("!! 请先填写脚本顶部的 APP_ID / APP_SECRET / PROJECT_ID / TENANT_ID")
        return

    print(f"== 凭证概要（校验是否填错） ==")
    print(f"   APP_ID     = {APP_ID}")
    print(f"   PROJECT_ID = {PROJECT_ID} (len={len(PROJECT_ID)})")
    print(f"   TENANT_ID  = {TENANT_ID} (len={len(TENANT_ID)})")
    if PROJECT_ID != PROJECT_ID.strip() or TENANT_ID != TENANT_ID.strip():
        print("   !! 警告：ID 前后有空格，这会导致 403/404")

    # [1] token
    code, body = request("1.appToken", "POST", "/appToken",
                         payload={"appId": APP_ID, "appSecret": APP_SECRET})
    if code != 200:
        print("\n>> 结论：AppId/AppSecret 有误（或应用被停用），后续无法继续。")
        return
    token = json.loads(body).get("appToken", "")
    print(f"    token 前 12 位: {token[:12]}…")

    # [2] 项目任务查询
    code, body = request("2.task/query", "GET",
                         f"/v3/project/{PROJECT_ID}/task/query",
                         params={"pageSize": 3}, token=token)
    bcode, bmsg = biz_error(body)
    if code == 403 or bcode == 403:
        print(f"\n>> 结论：403 = 应用未安装/未授权到该企业(TenantId)。tb 报错：{bmsg}")
        print("   处理三选一：")
        print("   a) tb 管理后台（应用管理）把此应用安装到 TenantId 对应的企业；")
        print("   b) TENANT_ID 填错了企业——从 tb 网页版 URL 或管理后台重新核对；")
        print("   c) 该项目其实属于另一个企业——PROJECT_ID 和 TENANT_ID 必须属于同一企业。")
        return
    if code != 200 or bcode != 200:
        print(f"\n>> 结论：task/query 异常（HTTP {code} / tb code {bcode}: {bmsg}），见上方响应原文。")
        return
    tasks = result_list(body)
    print(f"    返回 {len(tasks)} 条任务；uniqueId 样本: {[t.get('uniqueId') for t in tasks]}")

    # [3] 成员列表（可选优化项：失败不影响状态判定，仅无法按人过滤）
    code, mbody = request("3.member/list", "GET",
                          f"/v3/project/{PROJECT_ID}/member/list",
                          params={"pageSize": 100}, token=token)
    executor_id = None
    mcode, mmsg = biz_error(mbody)
    if code == 200 and mcode == 200:
        members = result_list(mbody)
        names = [(m.get("name"), m.get("nickname"), m.get("userId") or m.get("id")) for m in members]
        print(f"    成员数 {len(members)}；名单: {[n[0] for n in names][:20]}")
        if MEMBER_NAME:
            for name, nick, uid in names:
                if MEMBER_NAME in (name, nick):
                    executor_id = uid
                    print(f"    命中 '{MEMBER_NAME}' -> executorId = {uid}")
                    break
            if not executor_id:
                print(f"    !! '{MEMBER_NAME}' 不在名单中，请改用上面名单里的名字")
    else:
        print(f"    !! 成员接口不可用（HTTP {code} / tb {mcode}: {mmsg}）")
        print("    -> 非致命：跳过按人过滤，改用全量扫描判定状态（下方 [4b]）")

    # [4] q 搜索 uniqueId
    found = None    # [6] 版本勘探依赖；UNIQUE_ID 未填时保持 None
    if UNIQUE_ID:
        match = []
        code, body = request("4.q-search", "GET",
                             f"/v3/project/{PROJECT_ID}/task/query",
                             params={"q": UNIQUE_ID, "pageSize": 20}, token=token)
        if code == 200 and biz_error(body)[0] == 200:
            hits = result_list(body)
            match = [t for t in hits if str(t.get("uniqueId")) == UNIQUE_ID]
            print(f"    返回 {len(hits)} 条；uniqueId 精确命中: "
                  f"{'是 -> ' + str(match[0].get('content'))[:40] if match else '否'}")
        if match:
            found = match[0]   # q 命中也要供 [6] 勘探使用

        # [4b] 分页全量扫描：命中目标工单 + 收集同标题任务（排查 872/1005 这类同名双单）
        if not match:
            print("--- [4b.full-scan] 分页扫描项目全部任务（最多 30 页 x100）")
            page_token, total = "", 0
            all_tasks = []          # (uniqueId, content, isDone) 全量收集
            for page in range(30):
                params = {"pageSize": 100}
                if page_token:
                    params["pageToken"] = page_token
                code, body = request(f"4b.scan-p{page + 1}", "GET",
                                     f"/v3/project/{PROJECT_ID}/task/query",
                                     params=params, token=token, quiet=True)
                if code != 200 or biz_error(body)[0] != 200:
                    print(f"    第 {page + 1} 页失败（HTTP {code}），中止扫描")
                    break
                tasks = result_list(body)
                total += len(tasks)
                for t in tasks:
                    anc = t.get("ancestorIds") or []
                    parent = t.get("parentTaskId") or (anc[-1] if anc else "")
                    all_tasks.append((str(t.get("uniqueId")), str(t.get("content") or ""),
                                      t.get("isDone"), t.get("progress"),
                                      t.get("id") or "", parent))
                hit = next((t for t in tasks if str(t.get("uniqueId")) == UNIQUE_ID), None)
                if hit and found is None:
                    found = hit
                    print(f"    第 {page + 1} 页命中 #{UNIQUE_ID}: {str(hit.get('content'))[:50]}")
                    print(f"    isDone={hit.get('isDone')} progress={hit.get('progress')}")
                page_token = (json.loads(body).get("nextPageToken") or "")
                if not page_token:
                    break
            if not found:
                print(f"    扫描 {total} 条未命中 #{UNIQUE_ID} —— 工单可能在其他项目或已删除")
            # 同标题 + 父子层级排查（暴露 872/1005 总单/子单结构）
            if found:
                title = str(found.get("content") or "")
                found_tid = found.get("id") or ""
                same = [(u, d, p) for (u, c, d, p, _, _) in all_tasks if c == title]
                if len(same) > 1:
                    print(f"    !! 同标题任务共 {len(same)} 条『{title[:30]}』:")
                    for u, d, p in same:
                        print(f"       #{u}: isDone={d} progress={p}")
                # 子单：parentTaskId/ancestorIds 指向目标任务（tb 原生层级，非编号猜测）
                kids = [(u, c, d) for (u, c, d, p, tid, par) in all_tasks
                        if par and par == found_tid]
                if kids:
                    done_n = sum(1 for _, _, d in kids if d)
                    print(f"    目标 #{UNIQUE_ID} 的子单 {len(kids)} 条（已完成 {done_n}）:")
                    for u, c, d in kids[:10]:
                        print(f"       #{u}: isDone={d} {c[:36]}")
                    if done_n and not found.get("isDone"):
                        print("    -> 总单未完成+子单有完成：日报将显示【子单完成】/【需求单{阶段}】")
                else:
                    print(f"    目标 #{UNIQUE_ID} 无子单（层级字段判定）")
                # 若目标本身是子单，指出其总单
                found_parent = found.get("parentTaskId") or ((found.get("ancestorIds") or [None])[-1])
                if found_parent:
                    par = next(((u, c) for (u, c, d, p, tid, _) in all_tasks if tid == found_parent), None)
                    if par:
                        print(f"    注意：#{UNIQUE_ID} 本身是子单，其总单为 #{par[0]} {par[1][:30]}")
                # member/list 不可用时的绕路：从命中任务体里直接取 executorId
                if not executor_id and found:
                    executor_id = found.get("executorId")
                    if executor_id:
                        print(f"    从任务体提取 executorId = {executor_id}")
                        print("    -> 把它填进日报工具 tb 项目配置的 executorId，可免全量扫描")

    # [5] 按执行人 TQL：分页验证（一页 100 条不够——执行人任务多时目标可能在后几页）
    if executor_id:
        print(f"\n--- [5.by-executor] TQL q=executorId={executor_id}（分页，最多 30 页）")
        page_token, all_uids, hit, pages = "", [], None, 0
        first_body = None
        for page in range(30):
            params = {"q": f"executorId={executor_id}", "pageSize": 100}
            if page_token:
                params["pageToken"] = page_token
            code, body = request(f"5.p{page + 1}", "GET",
                                 f"/v3/project/{PROJECT_ID}/task/query",
                                 params=params, token=token, quiet=True)
            if code != 200 or biz_error(body)[0] != 200:
                print(f"    第 {page + 1} 页失败（HTTP {code}），中止")
                break
            if first_body is None:
                first_body = body
            tasks = result_list(body)
            pages += 1
            for t in tasks:
                all_uids.append(t.get("uniqueId"))
                if UNIQUE_ID and str(t.get("uniqueId")) == UNIQUE_ID and hit is None:
                    hit = t
            page_token = (json.loads(body).get("nextPageToken") or "")
            if not page_token or hit:
                break
        print(f"    共 {pages} 页 {len(all_uids)} 条；首页 uniqueId 样本: {all_uids[:20]}")
        if UNIQUE_ID:
            if hit:
                print(f"    目标 #{UNIQUE_ID} 命中于第 {pages} 页: isDone={hit.get('isDone')}")
                print("    -> 结论：TQL 按人过滤可用！把 executorId 填进程序 tb 配置，")
                print(f"       扫描量从全项目降到本人任务（{len(all_uids)} 条内）")
            else:
                print(f"    翻完 {pages} 页仍未命中 #{UNIQUE_ID}")
                print("    -> 若上面样本与 [2] 首页（1,2,3…）相同 = TQL 未生效（当全量用，程序会自动回退）；")
                print("       若样本确实被过滤但无 872 = 872 执行人不是此 ID（可能填的是子单执行人）")
    else:
        print("\n--- [5] 跳过：无 executorId（member/list 不可用且 [4b] 未命中任务）")

    # [6] 版本字段勘探（周进度功能前置调研）：导出目标任务的原始 JSON 关键字段，
    #     确认“版本(0.3.1.0/0.0.1.0)”在 tb 中存于何处：customfields / sprintId / 其他
    if found:
        print(f"\n--- [6.version-probe] 任务 #{UNIQUE_ID} 原始字段勘探（周进度功能调研）")
        keys = ("uniqueId", "content", "isDone", "progress", "dueDate", "startDate",
                "sprintId", "tasklistId", "stageId", "priority", "accomplishTime")
        for k in keys:
            print(f"    {k} = {found.get(k)!r}")
        cfs = found.get("customfields") or []
        print(f"    customfields 共 {len(cfs)} 个:")
        for cf in cfs:
            vals = [v.get("title") or v.get("metaString", "")[:40] for v in (cf.get("value") or [])]
            print(f"       cfId={cf.get('cfId')} type={cf.get('type')} value={vals}")
        print("    -> 把上面输出贴给 AI：确认版本号存在哪个字段，决定周进度按什么查询")
        # dueDate 有值则硬延期判定可用
        if found.get("dueDate"):
            print(f"    dueDate 有值（{found.get('dueDate')}）：延期可机器判定（dueDate<今天 && 未完成）")
        else:
            print("    dueDate 为空：无法机器判定硬延期，周进度只能标注『阶段停滞』类软风险")

    # [7] 迭代(Sprint)接口勘探：sprintId 有值 → 验证能否把 sprintId 换成版本名，
    #     以及能否按迭代列出全部任务（周进度功能的两条关键查询）
    sprint_id = (found or {}).get("sprintId")
    if sprint_id:
        print(f"\n--- [7.sprint-probe] 迭代接口勘探（sprintId={sprint_id}）")
        # 7a. 迭代列表：拿全部迭代的 id/name/日期（若 name 形如 0.0.1.0，版本=迭代 实锤）
        code, body = request("7a.sprint/list", "GET",
                             f"/v3/project/{PROJECT_ID}/sprint/list",
                             params={"pageSize": 100}, token=token)
        ok_list = False
        if code == 200 and biz_error(body)[0] == 200:
            sprints = result_list(body)
            ok_list = True
            print(f"    迭代共 {len(sprints)} 个:")
            for s in sprints[:20]:
                mark = "  <-- 目标任务所在迭代" if s.get("sprintId") == sprint_id or s.get("id") == sprint_id else ""
                print(f"       id={s.get('sprintId') or s.get('id')} name={s.get('name')!r} "
                      f"start={s.get('startDate')} due={s.get('dueDate')} status={s.get('status')}{mark}")
        else:
            bc, bm = biz_error(body)
            print(f"    !! sprint/list 不可用（HTTP {code} / tb {bc}: {bm[:80]}）")
        # 7b. 按迭代过滤任务：TQL sprintId=xxx（周进度“列出版本所有单子”的关键查询）
        #     分页验证（目标任务可能在后几页），并自动判定过滤是否真的生效
        print(f"\n--- [7b.by-sprint] TQL q=sprintId={sprint_id}（分页，最多 30 页）")
        page_token, uids, hit, pages, stats = "", [], None, 0, {"done": 0}
        fail = None
        for page in range(30):
            params = {"q": f"sprintId={sprint_id}", "pageSize": 100}
            if page_token:
                params["pageToken"] = page_token
            code, body = request(f"7b.p{page + 1}", "GET",
                                 f"/v3/project/{PROJECT_ID}/task/query",
                                 params=params, token=token, quiet=True)
            if code != 200 or biz_error(body)[0] != 200:
                bc, bm = biz_error(body)
                fail = f"HTTP {code} / tb {bc}: {bm[:80]}"
                break
            tasks = result_list(body)
            pages += 1
            for t in tasks:
                uids.append(t.get("uniqueId"))
                if t.get("isDone"):
                    stats["done"] += 1
                if UNIQUE_ID and str(t.get("uniqueId")) == UNIQUE_ID and hit is None:
                    hit = t
            page_token = (json.loads(body).get("nextPageToken") or "")
            if not page_token:
                break
        if fail:
            print(f"    !! 按迭代过滤失败（{fail}）")
        else:
            print(f"    共 {pages} 页 {len(uids)} 条（已完成 {stats['done']}）；首页样本: {uids[:20]}")
            # 判定过滤是否生效：与 [4b] 全量数对比
            if 'all_tasks' in dir() or True:
                total_scan = len(all_tasks) if 'all_tasks' in locals() and all_tasks else None
                if total_scan and len(uids) >= total_scan:
                    print(f"    !! 返回数({len(uids)}) >= 全量({total_scan})：TQL sprintId 疑似未生效（当全量用）")
                elif total_scan:
                    print(f"    过滤生效：{len(uids)}/{total_scan}（该迭代任务/项目全部）")
            if UNIQUE_ID:
                if hit:
                    print(f"    目标 #{UNIQUE_ID} 命中: isDone={hit.get('isDone')}")
                    print("    -> 结论：TQL 按迭代过滤可用！周进度可按 sprintId 一次拉出版本全部单子")
                else:
                    print(f"    翻完 {pages} 页仍无 #{UNIQUE_ID}：任务的 sprintId 与过滤值不符或 TQL 未生效")
        if not ok_list:
            print("    -> 若 7a/7b 均不可用：周进度退化方案 = 全量扫描后按任务 sprintId 客户端分组，")
            print("       版本名靠配置手动映射（sprintId -> 0.0.1.0）")

    print("\n== 诊断完成，把以上全部输出贴给 AI ==")


if __name__ == "__main__":
    main()
