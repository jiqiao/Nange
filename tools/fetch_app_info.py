#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
从蒲公英(PGYER)提取 App 的 名称/图标/版本/大小/更新时间，并合并写入本项目的
配置 assets/data/apps.json。

两种取数方式：
  A. 官方 API 2.0（推荐，稳定，不受页面改版影响）
     需要蒲公英账号的 _api_key，再配合 appKey 或应用短链接。
  B. 抓分享页 HTML（无需账号，模板改版可能需要调正则）

只依赖 Python 3 标准库，无需 pip 安装。

用法示例：
  # A1) 用 API + appKey（字段最全，含 iconUrl）
  py tools/fetch_app_info.py --api-key 你的_api_key --app-key 应用的appKey

  # A2) 用 API + 短链接（就是分享页网址最后那段，如 pgyer.com/beiliaodengji → beiliaodengji）
  py tools/fetch_app_info.py --api-key 你的_api_key --shortcut beiliaodengji

  # A3) 直接给分享页网址，脚本自动从 URL 取短链接
  py tools/fetch_app_info.py --api-key 你的_api_key --url https://www.pgyer.com/beiliaodengji

  # B1) 不带 api-key 时自动退化为抓页面
  py tools/fetch_app_info.py --url https://www.pgyer.com/beiliaodengji

  通用开关：
  --write           写入配置文件（默认只打印，不写盘）
  --download-icon   把图标下载到 assets/icons/ 并让 img 字段指向本地文件
  --config PATH     指定 apps.json 路径
  --dry-run         强制不写任何文件
  --self-test       离线自检：用官方文档示例数据验证字段映射，不联网

环境变量：PGYER_API_KEY 可作为 --api-key 的默认值；APP_ICON_DIR 可覆盖图标目录。
"""

import argparse
import datetime
import gzip
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request

UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/120.0 Safari/537.36")

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_CONFIG = os.path.join(ROOT, "assets", "data", "apps.json")
# 图标保存目录，可用环境变量 APP_ICON_DIR 覆盖（方便测试时写到临时目录）
ICON_DIR = os.environ.get("APP_ICON_DIR") or os.path.join(ROOT, "assets", "icons")

API_VIEW = "https://www.pgyer.com/apiv2/app/view"
API_BY_SHORTCUT = "https://www.pgyer.com/apiv2/app/getByShortcut"
ICON_CDN = "https://cdn-app-icon2.pgyer.com/{path}/{icon}?x-oss-process=image/resize,m_lfit,h_256,w_256/format,jpg"


# --------------------------------------------------------------------------
# 网络
# --------------------------------------------------------------------------
def fetch_html(url, timeout=30):
    req = urllib.request.Request(url, headers={
        "User-Agent": UA,
        "Accept": "text/html,application/xhtml+xml",
        "Accept-Encoding": "gzip",
        "Accept-Language": "zh-CN,zh;q=0.9",
    })
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read()
        if resp.headers.get("Content-Encoding") == "gzip":
            raw = gzip.decompress(raw)
        encoding = resp.headers.get_content_charset() or "utf-8"
    return raw.decode(encoding, errors="replace")


def api_post(url, params, timeout=30):
    """POST 表单到蒲公英 API，返回 data 字段（dict/list）；出错抛 RuntimeError。"""
    body = urllib.parse.urlencode(params, doseq=True).encode("utf-8")
    req = urllib.request.Request(url, data=body, headers={
        "User-Agent": UA,
        "Content-Type": "application/x-www-form-urlencoded",
        "Accept": "application/json",
    })
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        raw = resp.read().decode("utf-8", errors="replace")
    try:
        payload = json.loads(raw)
    except ValueError:
        raise RuntimeError("API 返回的不是 JSON：" + raw[:200])
    code = payload.get("code")
    if code not in (0, "0", None):
        raise RuntimeError("API 错误 code=%s message=%s" % (code, payload.get("message")))
    return payload.get("data")


# --------------------------------------------------------------------------
# 字段整理
# --------------------------------------------------------------------------
def format_size(num):
    """字节数 → 人类可读大小（与蒲公英页面一致，保留 1 位小数）。"""
    try:
        n = float(num)
    except (TypeError, ValueError):
        return str(num or "")
    if n <= 0:
        return ""
    for unit in ("B", "KB", "MB", "GB"):
        if n < 1024 or unit == "GB":
            if unit == "B":
                return "%d B" % n
            return "%.1f %s" % (n, unit)
        n /= 1024.0
    return ""


def date_only(text):
    """'2025-01-01 10:05:00' → '2025-01-01'；已是日期则原样返回。"""
    text = (text or "").strip()
    if not text:
        return ""
    m = re.match(r"^(\d{4}-\d{2}-\d{2})", text)
    return m.group(1) if m else text


def relative_to_date(text):
    """把「1 天前」「3 小时前」「刚刚」转成 YYYY-MM-DD；无法精确换算则原样返回。"""
    text = (text or "").strip()
    today = datetime.date.today()
    if not text:
        return ""
    if text in ("刚刚", "今天", "今天更新"):
        return today.isoformat()
    m = re.match(r"^(\d+)\s*(分钟|小时|天|周|月|年)\s*前$", text)
    if m:
        n, unit = int(m.group(1)), m.group(2)
        days = {"分钟": 0, "小时": 0, "天": n, "周": n * 7}.get(unit)
        if days is not None:
            return (today - datetime.timedelta(days=days)).isoformat()
        return text  # 月/年：粗略换算会失真，保留原文
    return text


def icon_url_from_key(build_icon):
    """按官方规则拼图标地址：buildIconPath 为 buildIcon 前 5 个字符用 / 连接。"""
    if not build_icon:
        return ""
    head = build_icon[:5]
    path = "/".join(head)
    return ICON_CDN.format(path=path, icon=build_icon)


def map_app_view(data):
    """把 /apiv2/app/view 的 data 映射成 apps.json 的一条记录。"""
    data = data or {}
    icon = data.get("iconUrl") or icon_url_from_key(data.get("buildIcon", ""))
    shortcut = data.get("buildShortcutUrl", "")
    entry = {
        "name": data.get("buildName", ""),
        "url": ("https://www.pgyer.com/" + shortcut) if shortcut else "",
        "icon": "fa-solid fa-mobile-screen-button",
        "version": data.get("buildVersion", ""),
        "size": format_size(data.get("buildFileSize")),
        "updated": date_only(data.get("buildUpdated") or data.get("buildCreated")),
    }
    if icon:
        entry["img"] = icon
    if data.get("buildBuildVersion"):
        entry["build"] = str(data["buildBuildVersion"])
    return entry


def map_shortcut(data):
    """把 /apiv2/app/getByShortcut 的 data 映射成 apps.json 的一条记录（无图标）。"""
    data = data or {}
    shortcut = data.get("buildShortcutUrl", "")
    entry = {
        "name": data.get("buildName", ""),
        "url": ("https://www.pgyer.com/" + shortcut) if shortcut else "",
        "icon": "fa-solid fa-mobile-screen-button",
        "version": data.get("buildVersion", ""),
        "size": format_size(data.get("buildFileSize")),
        "updated": date_only(data.get("buildCreated")),
    }
    if data.get("buildBuildVersion"):
        entry["build"] = str(data["buildBuildVersion"])
    return entry


# --------------------------------------------------------------------------
# 抓页面（方案 B）
# --------------------------------------------------------------------------
def first_match(patterns, text):
    for p in patterns:
        m = re.search(p, text, re.S | re.I)
        if m:
            return m.group(1).strip()
    return ""


def parse_page(url):
    html = fetch_html(url)
    info = {}
    info["name"] = first_match([
        r'<meta[^>]+property=["\']og:title["\'][^>]+content=["\']([^"\']+)["\']',
        r'<meta[^>]+content=["\']([^"\']+)["\'][^>]+property=["\']og:title["\']',
        r"<h1[^>]*>\s*([^<]+?)\s*</h1>",
        r"<title>\s*(.+?)\s*[-–|]",
    ], html)
    info["icon_url"] = first_match([
        r'<meta[^>]+property=["\']og:image["\'][^>]+content=["\']([^"\']+)["\']',
        r'<link[^>]+rel=["\']apple-touch-icon["\'][^>]+href=["\']([^"\']+)["\']',
    ], html)
    info["version"] = first_match([r"版本\s*[：:]\s*([0-9][0-9A-Za-z._\-]*)"], html)
    info["build"] = first_match([r"\(build\s*(\d+)\)"], html)
    info["size"] = first_match([r"大小\s*[：:]\s*([0-9.]+\s*[KMGT]i?B)"], html)
    info["updated_raw"] = first_match([r"更新时间\s*[：:]\s*([^<\s][^<]*)?"], html)
    info["updated"] = relative_to_date(info["updated_raw"])
    return info


def page_icon(url):
    """只从页面拿图标地址（API 的 getByShortcut 不返回图标时用它补齐）。"""
    try:
        html = fetch_html(url)
    except Exception:
        return ""
    return first_match([
        r'<meta[^>]+property=["\']og:image["\'][^>]+content=["\']([^"\']+)["\']',
        r'<link[^>]+rel=["\']apple-touch-icon["\'][^>]+href=["\']([^"\']+)["\']',
    ], html)


def shortcut_from_url(url):
    """https://www.pgyer.com/beiliaodengji → beiliaodengji"""
    path = urllib.parse.urlparse(url).path.strip("/")
    return path.split("/")[0] if path else ""


# --------------------------------------------------------------------------
# 写盘
# --------------------------------------------------------------------------
def make_slug(info):
    slug = re.sub(r"[^0-9A-Za-z\u4e00-\u9fa5]+", "-", info.get("name") or "app").strip("-")
    return slug or "app"


def download_icon(url, slug):
    """下载图标并按真实 Content-Type 决定扩展名，返回相对项目根目录的路径。"""
    if not url:
        return ""
    os.makedirs(ICON_DIR, exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(req, timeout=60) as resp:
        data = resp.read()
        ctype = (resp.headers.get("Content-Type") or "").lower()
    if "png" in ctype:
        ext = ".png"
    elif "webp" in ctype:
        ext = ".webp"
    elif "gif" in ctype:
        ext = ".gif"
    elif "jpeg" in ctype or "jpg" in ctype:
        ext = ".jpg"
    else:
        ext = ".png"
    dest = os.path.join(ICON_DIR, slug + ext)
    with open(dest, "wb") as f:
        f.write(data)
    return os.path.relpath(dest, ROOT).replace("\\", "/")


def merge_into_config(config_path, entries):
    with open(config_path, "r", encoding="utf-8-sig") as f:
        data = json.load(f)
    apps = data.setdefault("apps", [])
    added, updated = [], []
    for entry in entries:
        idx = next((i for i, a in enumerate(apps) if a.get("name") == entry["name"]), None)
        if idx is None:
            apps.append(entry)
            added.append(entry["name"])
        else:
            apps[idx].update({k: v for k, v in entry.items() if v})
            updated.append(entry["name"])
    payload = json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    with open(config_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(payload)
    return added, updated


# --------------------------------------------------------------------------
# 离线自检：用官方文档的响应示例验证字段映射
# --------------------------------------------------------------------------
SAMPLE_VIEW = {
    "code": 0, "message": "", "data": {
        "buildKey": "a1b2c3d4e5f6", "buildType": 2, "buildIsLastest": 1,
        "buildFileSize": 255747686, "buildName": "示例应用",
        "iconUrl": "https://cdn-app-icon2.pgyer.com/1/2/3/a/b/123abcdefaaa",
        "buildVersion": "1.1", "buildVersionNo": "28", "buildBuildVersion": 5,
        "buildIdentifier": "com.example.app", "buildIcon": "123abcdefaaa",
        "buildShortcutUrl": "abcd",
        "buildCreated": "2025-01-01 10:00:00", "buildUpdated": "2025-01-01 10:05:00",
    },
}


def self_test():
    entry = map_app_view(SAMPLE_VIEW["data"])
    expect = {"name": "示例应用", "version": "1.1", "size": "243.9 MB",
              "updated": "2025-01-01", "build": "5", "url": "https://www.pgyer.com/abcd"}
    ok = True
    for k, v in expect.items():
        got = entry.get(k)
        flag = "OK " if got == v else "FAIL"
        if got != v:
            ok = False
        print("[%s] %s = %r（期望 %r）" % (flag, k, got, v))
    key_icon = icon_url_from_key("123abcdefaaa")
    print("[INFO] buildIcon 拼出的图标地址 = %s" % key_icon)
    print("\n自检结果：%s" % ("通过" if ok else "有字段不符合预期"))
    return 0 if ok else 1


# --------------------------------------------------------------------------
def main():
    ap = argparse.ArgumentParser(description="提取 App 信息并写进 apps.json")
    ap.add_argument("--url", action="append", default=[], help="蒲公英分享页地址，可重复")
    ap.add_argument("--app-key", action="append", default=[],
                    help="应用的 appKey（API 方案，可重复，与 --url 二选一）")
    ap.add_argument("--shortcut", action="append", default=[],
                    help="应用短链接代码，如 beiliaodengji（可重复）")
    ap.add_argument("--api-key", default=os.environ.get("PGYER_API_KEY", ""),
                    help="蒲公英 _api_key，也可用环境变量 PGYER_API_KEY")
    ap.add_argument("--config", default=DEFAULT_CONFIG, help="apps.json 路径")
    ap.add_argument("--write", action="store_true", help="写入配置文件（默认只打印）")
    ap.add_argument("--download-icon", action="store_true", help="下载图标到 assets/icons/")
    ap.add_argument("--dry-run", action="store_true", help="强制不写任何文件")
    ap.add_argument("--self-test", action="store_true", help="离线自检字段映射")
    args = ap.parse_args()

    if args.self_test:
        raise SystemExit(self_test())

    if not (args.url or args.app_key or args.shortcut):
        raise SystemExit("请至少给一个 --url / --app-key / --shortcut")

    entries = []
    tasks = []
    for k in args.app_key:
        tasks.append(("app_key", k))
    for s in args.shortcut:
        tasks.append(("shortcut", s))
    for u in args.url:
        tasks.append(("url", u))

    for kind, value in tasks:
        try:
            if kind == "app_key":
                if not args.api_key:
                    raise RuntimeError("用 --app-key 需要同时提供 --api-key")
                entry = map_app_view(api_post(API_VIEW, {"_api_key": args.api_key, "appKey": value}))
                source = "API app/view"
            elif kind == "shortcut":
                if not args.api_key:
                    raise RuntimeError("用 --shortcut 需要同时提供 --api-key")
                entry = map_shortcut(api_post(API_BY_SHORTCUT,
                                              {"_api_key": args.api_key, "buildShortcutUrl": value}))
                source = "API getByShortcut"
            else:  # url
                if args.api_key:
                    sc = shortcut_from_url(value)
                    if not sc:
                        raise RuntimeError("无法从网址解析出短链接代码：" + value)
                    entry = map_shortcut(api_post(API_BY_SHORTCUT,
                                                  {"_api_key": args.api_key, "buildShortcutUrl": sc}))
                    entry["url"] = value
                    if not entry.get("img"):
                        icon = page_icon(value)
                        if icon:
                            entry["img"] = icon
                    source = "API getByShortcut + 页面图标"
                else:
                    info = parse_page(value)
                    entry = {
                        "name": info.get("name", ""),
                        "url": value,
                        "icon": "fa-solid fa-mobile-screen-button",
                        "version": info.get("version", ""),
                        "size": info.get("size", ""),
                        "updated": info.get("updated", ""),
                    }
                    if info.get("icon_url"):
                        entry["img"] = info["icon_url"]
                    if info.get("build"):
                        entry["build"] = info["build"]
                    source = "网页抓取（无 API Key）"
        except Exception as e:
            print("[失败] %s: %s\n  %s" % (kind, value, e), file=sys.stderr)
            continue

        if args.download_icon and not args.dry_run and entry.get("img"):
            try:
                entry["img"] = download_icon(entry["img"], make_slug(entry))
            except Exception as e:
                print("[图标下载失败] %s" % e, file=sys.stderr)

        print("[来源] %s" % source)
        print(json.dumps({
            "名称": entry.get("name", ""),
            "版本": entry.get("version", ""),
            "build": entry.get("build", ""),
            "大小": entry.get("size", ""),
            "更新时间": entry.get("updated", ""),
            "图标": entry.get("img", ""),
            "跳转地址": entry.get("url", ""),
        }, ensure_ascii=False, indent=2))
        entries.append(entry)

    if not entries:
        raise SystemExit("没有可用结果，未做任何修改")

    if not args.write or args.dry_run:
        print("\n[dry-run] 未写入配置文件。确认无误后加 --write 执行写入。")
        return

    added, updated = merge_into_config(args.config, entries)
    print("\n已写入 %s：新增 %d 条 %s，更新 %d 条 %s"
          % (os.path.relpath(args.config, ROOT), len(added), added, len(updated), updated))


if __name__ == "__main__":
    main()
