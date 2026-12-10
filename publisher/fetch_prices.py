#!/usr/bin/env python3
"""
auxForever Hourly Blizzard Auction House Price Publisher.

Stdlib-only Python 3 script run by GitHub Actions once an hour.
Fetches WoW: Forever auction house snapshots from Blizzard's Battle.net Game Data API
across all regions (us, eu, kr, tw), computes auxForever's exact market price and
14-day weighted median usual price, and writes compact, integer-only JSON files
to the output directory (published to the orphan `data` branch).

Credentials are read strictly from environment variables (BLIZZARD_CLIENT_ID and
BLIZZARD_CLIENT_SECRET) and never written to disk or logs.
"""

from __future__ import annotations

import base64
import gzip
import json
import math
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

# Matches auxForever/core/history.lua constants exactly.
SCHEMA_VERSION = 1
MARKET_SHARE = 0.05
MAX_POINTS = 14
HALF_LIFE = 7.0
FORGET_DAYS = 90

REGIONS = ("us", "eu", "kr", "tw")

# Known WoW: Forever auction house IDs (verified by community API probes, Nov 2026).
# Unknown future house IDs are discovered dynamically and preserved cleanly.
KNOWN_HOUSES: Dict[int, Tuple[str, str, str, str]] = {
    # house_id: (slug, label, ruleset, faction)
    110: ("pvp-alliance",      "PvP - Alliance",           "pvp",      "alliance"),
    111: ("normal-alliance",   "Normal - Alliance",        "normal",   "alliance"),
    112: ("hardcore-alliance", "Hardcore - Alliance",      "hardcore", "alliance"),
    113: ("pvp-horde",         "PvP - Horde",              "pvp",      "horde"),
    114: ("normal-horde",      "Normal - Horde",           "normal",   "horde"),
    115: ("hardcore-horde",    "Hardcore - Horde",         "hardcore", "horde"),
    116: ("pvp-neutral",       "PvP - Blackwater",         "pvp",      "neutral"),
    117: ("normal-neutral",    "Normal - Blackwater",      "normal",   "neutral"),
    118: ("hardcore-neutral",  "Hardcore - Blackwater",    "hardcore", "neutral"),
    119: ("rp-alliance",       "RP - Alliance",            "rp",       "alliance"),
    120: ("rp-horde",          "RP - Horde",               "rp",       "horde"),
    121: ("rp-neutral",        "RP - Blackwater",          "rp",       "neutral"),
    123: ("rppvp-alliance",    "RP-PvP - Alliance",        "rppvp",    "alliance"),
    124: ("rppvp-horde",       "RP-PvP - Horde",           "rppvp",    "horde"),
    125: ("rppvp-neutral",     "RP-PvP - Blackwater",      "rppvp",    "neutral"),
}

USER_AGENT = "auxForever-price-publisher/1.0 (+https://github.com/TylerHampton/aux-forever-companion)"
SEMVER_RE = re.compile(r"^\d{1,4}\.\d{1,4}\.\d{1,4}$")


def normalize_app_version(raw: Optional[str]) -> Optional[str]:
    if not isinstance(raw, str):
        return None
    s = raw.strip()
    if s.startswith(("v", "V")):
        s = s[1:]
    if SEMVER_RE.match(s):
        return s
    return None


def build_manifest_payload(
    now_ts: int,
    manifest_regions: Dict[str, Any],
    app_version: Optional[str] = None,
    prev_manifest: Optional[Dict[str, Any]] = None,
) -> Dict[str, Any]:
    payload: Dict[str, Any] = {
        "v": SCHEMA_VERSION,
        "u": now_ts,
        "regions": manifest_regions,
    }
    ver = normalize_app_version(app_version)
    if not ver and isinstance(prev_manifest, dict):
        ver = normalize_app_version(prev_manifest.get("app_version"))
    if ver:
        payload["app_version"] = ver
    return payload


def compute_market_price(entries: List[Tuple[int, int]]) -> Optional[Tuple[int, int, int]]:
    """
    Compute (market_copper, lowest_copper, total_units) matching auxForever/core/history.lua.

    entries: list of (unit_price_copper, units) pairs with unit_price > 0 and units > 0.
    Market price is the middle unit price of the cheapest MARKET_SHARE (5%) of listed units.
    """
    valid = [(int(p), int(q)) for p, q in entries if p > 0 and q > 0]
    if not valid:
        return None
    valid.sort(key=lambda pair: pair[0])
    total = sum(q for _, q in valid)
    if total <= 0:
        return None
    lowest = valid[0][0]
    share_units = max(1, math.ceil(total * MARKET_SHARE))
    middle = math.ceil(share_units / 2)
    seen = 0
    market = lowest
    for price, qty in valid:
        seen += qty
        market = price
        if seen >= middle:
            break
    return market, lowest, total


def compute_weighted_median(points: List[Tuple[int, int]]) -> Optional[int]:
    """
    Compute multi-day usual price matching auxForever/core/history.lua.

    points: list of (day_number, price_copper), sorted newest day first (or any order).
    Each day's weight halves every HALF_LIFE (7) days relative to the newest point.
    """
    if not points:
        return None
    newest_day = max(day for day, _ in points)
    weighted: List[Tuple[int, float]] = []
    total_weight = 0.0
    for day, price in points:
        if price <= 0:
            continue
        age = max(0, newest_day - day)
        w = 0.5 ** (age / HALF_LIFE)
        total_weight += w
        weighted.append((price, w))
    if not weighted or total_weight <= 0:
        return None
    weighted.sort(key=lambda pair: pair[0])
    cumulative = 0.0
    threshold = 0.5 - 1e-9
    for price, w in weighted:
        cumulative += w / total_weight
        if cumulative >= threshold:
            return price
    return weighted[-1][0]


def aggregate_auctions(
    regular_auctions: List[Dict[str, Any]],
    commodity_auctions: List[Dict[str, Any]],
) -> Tuple[Dict[int, Tuple[int, int, int]], Dict[str, int]]:
    """
    Aggregate regular + commodity Blizzard auction records into per-item
    (market_copper, lowest_copper, total_units).

    Returns (item_prices, stats).
    """
    by_item: Dict[int, List[Tuple[int, int]]] = {}
    stats = {
        "regular_count": len(regular_auctions),
        "commodity_count": len(commodity_auctions),
        "bid_only_skipped": 0,
        "bonus_list_auctions": 0,
    }

    for auc in regular_auctions:
        item = auc.get("item")
        if not isinstance(item, dict):
            continue
        item_id = item.get("id")
        if not isinstance(item_id, int) or item_id <= 0:
            continue
        if item.get("bonus_lists"):
            stats["bonus_list_auctions"] += 1
        buyout = auc.get("buyout")
        if not isinstance(buyout, int) or buyout <= 0:
            stats["bid_only_skipped"] += 1
            continue
        qty = auc.get("quantity", 1)
        if not isinstance(qty, int) or qty <= 0:
            qty = 1
        unit_price = math.ceil(buyout / qty)
        if unit_price <= 0:
            continue
        by_item.setdefault(item_id, []).append((unit_price, qty))

    for auc in commodity_auctions:
        item = auc.get("item")
        if not isinstance(item, dict):
            continue
        item_id = item.get("id")
        if not isinstance(item_id, int) or item_id <= 0:
            continue
        unit_price = auc.get("unit_price")
        qty = auc.get("quantity", 1)
        if not isinstance(unit_price, int) or unit_price <= 0:
            continue
        if not isinstance(qty, int) or qty <= 0:
            qty = 1
        by_item.setdefault(item_id, []).append((unit_price, qty))

    result: Dict[int, Tuple[int, int, int]] = {}
    for item_id, entries in by_item.items():
        computed = compute_market_price(entries)
        if computed is not None:
            result[item_id] = computed

    return result, stats


def update_history_state(
    state: Dict[str, Any],
    snapshot: Dict[int, Tuple[int, int, int]],
    now_ts: int,
) -> Dict[str, List[int]]:
    """
    Roll state forward to `now_ts`, merge today's snapshot, prune items unseen > FORGET_DAYS,
    and return the compact public item map:
      item_id_str -> [market_copper, lowest_copper, usual14d_copper, units_listed, complete_days]

    State schema per item_id_str:
      {
        "day": int (UTC day number),
        "low": int,
        "market": int,
        "units": int,
        "points": [[day, market_price], ...]  # up to MAX_POINTS past days, newest first
      }
    """
    today = int(now_ts // 86400)
    items_state: Dict[str, Dict[str, Any]] = state.setdefault("items", {})

    # 1. Roll over any stale items whose stored "day" is before today, and drop >90d unseen.
    stale_keys: List[str] = []
    for key, rec in items_state.items():
        rec_day = int(rec.get("day", today))
        points: List[List[int]] = rec.get("points", [])
        if rec_day < today:
            day_price = rec.get("market") or rec.get("low")
            if isinstance(day_price, int) and day_price > 0:
                points = [[rec_day, day_price]] + [p for p in points if p[0] != rec_day]
                points = points[:MAX_POINTS]
            rec["day"] = today
            rec["low"] = None
            rec["market"] = None
            rec["units"] = 0
            rec["points"] = points

        newest_seen = None
        if rec.get("market") or rec.get("low"):
            newest_seen = rec["day"]
        elif points:
            newest_seen = points[0][0]
        if newest_seen is None or (today - newest_seen) > FORGET_DAYS:
            stale_keys.append(key)

    for key in stale_keys:
        del items_state[key]

    # 2. Apply latest snapshot for items currently listed.
    for item_id, (market, lowest, units) in snapshot.items():
        key = str(item_id)
        rec = items_state.get(key)
        if rec is None:
            rec = {"day": today, "low": lowest, "market": market, "units": units, "points": []}
            items_state[key] = rec
        else:
            rec["day"] = today
            rec["market"] = market
            rec["units"] = units
            prev_low = rec.get("low")
            rec["low"] = lowest if (not isinstance(prev_low, int) or lowest < prev_low) else prev_low

    # 3. Build compact public numeric map.
    public_items: Dict[str, List[int]] = {}
    for key in sorted(items_state.keys(), key=lambda s: int(s)):
        rec = items_state[key]
        points = [(int(p[0]), int(p[1])) for p in rec.get("points", []) if len(p) >= 2 and p[1] > 0]
        today_market = rec.get("market")
        today_low = rec.get("low")
        today_units = int(rec.get("units") or 0)

        if isinstance(today_market, int) and today_market > 0:
            latest_market = today_market
            latest_low = today_low if isinstance(today_low, int) and today_low > 0 else today_market
            complete_days = min(MAX_POINTS, len(points) + 1)
        elif points:
            latest_market = points[0][1]
            latest_low = points[0][1]
            today_units = 0
            complete_days = len(points)
        else:
            continue

        usual = compute_weighted_median(points) if points else latest_market
        if usual is None or usual <= 0:
            usual = latest_market

        public_items[key] = [
            int(latest_market),
            int(latest_low),
            int(usual),
            int(today_units),
            int(complete_days),
        ]

    state["updated"] = int(now_ts)
    return public_items


def slugify_house(house_id: int, raw_name: Optional[str]) -> Tuple[str, str, str, str]:
    """Return (slug, label, ruleset, faction) for a house ID."""
    if house_id in KNOWN_HOUSES:
        return KNOWN_HOUSES[house_id]
    clean = re.sub(r"[^a-z0-9]+", "-", (raw_name or "").lower()).strip("-")
    faction = "neutral"
    if "alliance" in clean:
        faction = "alliance"
    elif "horde" in clean:
        faction = "horde"
    label = f"{raw_name or 'House'} ({house_id})"
    return f"house-{house_id}", label, "unknown", faction


@dataclass
class FetchResult:
    status: int
    data: Optional[Dict[str, Any]]
    last_modified: Optional[str]


TRANSIENT_HTTP_CODES = {429, 500, 502, 503, 504}
DEFAULT_RETRY_DELAYS = (2.0, 6.0)
ALLOWED_BLIZZARD_HOSTS = {f"{r}.api.blizzard.com" for r in REGIONS}


def validate_blizzard_url(url: str, region: Optional[str] = None) -> str:
    """Require an official HTTPS Blizzard API URL so OAuth Bearer tokens can never leak off-host."""
    if not isinstance(url, str) or not url:
        raise ValueError("Blizzard API URL must be a non-empty string.")
    parsed = urllib.parse.urlsplit(url)
    if parsed.scheme != "https":
        raise ValueError(f"Blocked non-HTTPS Blizzard API URL: {url}")
    if parsed.username or parsed.password or parsed.port is not None:
        raise ValueError(f"Blocked Blizzard API URL with userinfo or custom port: {url}")
    host = (parsed.hostname or "").lower()
    if region is not None:
        expected = f"{region.lower()}.api.blizzard.com"
        if host != expected:
            raise ValueError(f"Blocked Blizzard API URL outside {expected}: {url}")
    elif host not in ALLOWED_BLIZZARD_HOSTS:
        raise ValueError(f"Blocked non-Blizzard API host: {host or url}")
    return url


class _BlizzardSafeRedirectHandler(urllib.request.HTTPRedirectHandler):
    """Block any redirect outside official Blizzard API/OAuth hosts."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        target = urllib.parse.urljoin(req.full_url, newurl)
        parsed = urllib.parse.urlsplit(target)
        host = (parsed.hostname or "").lower()
        if parsed.scheme != "https" or parsed.username or parsed.password or parsed.port is not None:
            raise urllib.error.HTTPError(req.full_url, code, f"Blocked unsafe redirect to {target}", headers, fp)
        if host not in ALLOWED_BLIZZARD_HOSTS and host != "oauth.battle.net":
            raise urllib.error.HTTPError(req.full_url, code, f"Blocked off-host redirect to {host}", headers, fp)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


class BlizzardClient:
    """Minimal stdlib-only Battle.net Game Data API client with retry and token refresh."""

    def __init__(
        self,
        client_id: str,
        client_secret: str,
        timeout: int = 60,
        retry_delays: Tuple[float, ...] = DEFAULT_RETRY_DELAYS,
        sleep_fn=time.sleep,
        urlopen_fn=None,
    ) -> None:
        self.client_id = client_id
        self.client_secret = client_secret
        self.timeout = timeout
        self.retry_delays = retry_delays
        self._sleep = sleep_fn
        if urlopen_fn is None:
            self._urlopen = urllib.request.build_opener(_BlizzardSafeRedirectHandler()).open
        else:
            self._urlopen = urlopen_fn
        self._token: Optional[str] = None

    def _open_with_retry(self, req: urllib.request.Request, label: str):
        attempts = len(self.retry_delays) + 1
        last_err: Optional[Exception] = None
        for attempt in range(attempts):
            try:
                return self._urlopen(req, timeout=self.timeout)
            except urllib.error.HTTPError as err:
                if err.code in TRANSIENT_HTTP_CODES and attempt < len(self.retry_delays):
                    delay = self.retry_delays[attempt]
                    print(
                        f"[{label}] transient HTTP {err.code}, retrying in {delay:.0f}s "
                        f"(attempt {attempt + 2}/{attempts})...",
                        file=sys.stderr,
                    )
                    self._sleep(delay)
                    last_err = err
                    continue
                raise
            except (urllib.error.URLError, TimeoutError, OSError) as err:
                if attempt < len(self.retry_delays):
                    delay = self.retry_delays[attempt]
                    print(
                        f"[{label}] transient network error ({err}), retrying in {delay:.0f}s "
                        f"(attempt {attempt + 2}/{attempts})...",
                        file=sys.stderr,
                    )
                    self._sleep(delay)
                    last_err = err
                    continue
                raise
        if last_err:
            raise last_err
        raise RuntimeError(f"[{label}] request failed without response")

    def get_token(self, force_refresh: bool = False) -> str:
        if self._token and not force_refresh:
            return self._token
        self._token = None
        creds = base64.b64encode(f"{self.client_id}:{self.client_secret}".encode("utf-8")).decode("ascii")
        url = "https://oauth.battle.net/token"
        req = urllib.request.Request(
            url,
            data=b"grant_type=client_credentials",
            method="POST",
            headers={
                "Authorization": f"Basic {creds}",
                "Content-Type": "application/x-www-form-urlencoded",
                "User-Agent": USER_AGENT,
            },
        )
        try:
            with self._open_with_retry(req, "oauth.battle.net") as resp:
                payload = json.loads(resp.read().decode("utf-8"))
        except urllib.error.HTTPError as err:
            raise RuntimeError(f"OAuth token fetch failed ({url}): HTTP {err.code} {err.reason}") from err
        token = payload.get("access_token")
        if not token:
            raise RuntimeError("Battle.net OAuth token response missing access_token")
        self._token = token
        return token

    def get_json(
        self,
        url: str,
        if_modified_since: Optional[str] = None,
        expected_region: Optional[str] = None,
    ) -> FetchResult:
        validate_blizzard_url(url, region=expected_region)
        for auth_try in range(2):
            token = self.get_token(force_refresh=(auth_try > 0))
            headers = {
                "Authorization": f"Bearer {token}",
                "Accept-Encoding": "gzip",
                "User-Agent": USER_AGENT,
            }
            if if_modified_since:
                headers["If-Modified-Since"] = if_modified_since
            req = urllib.request.Request(url, method="GET", headers=headers)
            try:
                with self._open_with_retry(req, url) as resp:
                    raw = resp.read()
                    if resp.headers.get("Content-Encoding", "").lower() == "gzip":
                        raw = gzip.decompress(raw)
                    return FetchResult(
                        status=resp.status,
                        data=json.loads(raw.decode("utf-8")),
                        last_modified=resp.headers.get("Last-Modified"),
                    )
            except urllib.error.HTTPError as err:
                if err.code == 304:
                    return FetchResult(status=304, data=None, last_modified=if_modified_since)
                if err.code == 404:
                    return FetchResult(status=404, data=None, last_modified=None)
                if err.code == 401 and auth_try == 0:
                    print(f"[{url}] HTTP 401, refreshing Battle.net OAuth token once...", file=sys.stderr)
                    self._token = None
                    continue
                raise RuntimeError(f"GET {url} failed: HTTP {err.code} {err.reason}") from err
        raise RuntimeError(f"GET {url} failed after OAuth refresh")


def load_gzip_json(path: Path) -> Dict[str, Any]:
    if not path.exists():
        return {}
    with gzip.open(path, "rt", encoding="utf-8") as fh:
        return json.load(fh)


def save_gzip_json(path: Path, data: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    with gzip.open(tmp, "wt", encoding="utf-8", compresslevel=6) as fh:
        json.dump(data, fh, separators=(",", ":"))
    tmp.replace(path)


def save_json(path: Path, data: Dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_text(json.dumps(data, separators=(",", ":"), ensure_ascii=True), encoding="utf-8")
    tmp.replace(path)


def discover_region_houses(client: BlizzardClient, region: str) -> Dict[int, Dict[str, Any]]:
    """Discover unique auction house entries for a Forever region."""
    base = f"https://{region}.api.blizzard.com"
    ns = f"dynamic-forever-{region}"
    rulesets_res = client.get_json(f"{base}/data/wow/ruleset/index?namespace={ns}", expected_region=region)
    if rulesets_res.status != 200 or not rulesets_res.data:
        raise RuntimeError(f"[{region}] Failed to fetch ruleset index (HTTP {rulesets_res.status})")

    rulesets = rulesets_res.data.get("rulesets") or []
    houses: Dict[int, Dict[str, Any]] = {}

    for rs in rulesets:
        rs_id = rs.get("id")
        if not isinstance(rs_id, int):
            continue
        # Blizzard changed between /auctions/index and /auctions/ during launch; try both.
        idx_res = client.get_json(f"{base}/data/wow/ruleset/{rs_id}/auctions/index?namespace={ns}", expected_region=region)
        if idx_res.status == 404:
            idx_res = client.get_json(f"{base}/data/wow/ruleset/{rs_id}/auctions/?namespace={ns}", expected_region=region)
        if idx_res.status != 200 or not idx_res.data:
            continue
        for entry in idx_res.data.get("auctions") or []:
            hid = entry.get("id")
            href = (entry.get("key") or {}).get("href")
            if isinstance(hid, int) and href and hid not in houses:
                try:
                    validate_blizzard_url(href, region=region)
                except ValueError as exc:
                    print(f"[{region}] WARNING: ignoring unexpected house href for {hid}: {exc}", file=sys.stderr)
                    continue
                name_obj = entry.get("name")
                en_name = name_obj.get("en_US") if isinstance(name_obj, dict) else str(name_obj or "")
                houses[hid] = {"id": hid, "href": href, "name": en_name}
        # Forever exposes all region houses on every ruleset index; once found, avoid redundant index calls.
        if len(houses) >= len(KNOWN_HOUSES):
            break

    return houses


def ensure_namespace(url: str, namespace: str) -> str:
    parsed = urllib.parse.urlsplit(url)
    query = urllib.parse.parse_qs(parsed.query)
    if "namespace" not in query:
        sep = "&" if parsed.query else ""
        return urllib.parse.urlunsplit(
            (parsed.scheme, parsed.netloc, parsed.path, f"{parsed.query}{sep}namespace={namespace}", parsed.fragment)
        )
    return url


def publish_all(
    out_dir: Path,
    state_dir: Path,
    regions: Tuple[str, ...] = REGIONS,
    app_version: Optional[str] = None,
) -> int:
    client_id = os.environ.get("BLIZZARD_CLIENT_ID", "").strip()
    client_secret = os.environ.get("BLIZZARD_CLIENT_SECRET", "").strip()
    if not client_id or not client_secret:
        print("ERROR: BLIZZARD_CLIENT_ID and BLIZZARD_CLIENT_SECRET must be set.", file=sys.stderr)
        return 1

    client = BlizzardClient(client_id, client_secret)
    now_ts = int(time.time())

    # Load previous index so a transient regional outage keeps previously published regions intact.
    index_path = out_dir / "index.json"
    prev_index: Dict[str, Any] = {}
    if index_path.exists():
        try:
            prev_index = json.loads(index_path.read_text(encoding="utf-8"))
        except Exception:
            prev_index = {}

    manifest_regions: Dict[str, Dict[str, Any]] = dict(prev_index.get("regions") or {})
    total_updated = 0
    any_success = False

    for region in regions:
        t0 = time.time()
        ns = f"dynamic-forever-{region}"
        try:
            houses = discover_region_houses(client, region)
        except Exception as exc:
            print(f"[{region}] WARNING: skipping region due to error: {exc}", file=sys.stderr)
            continue

        if not houses:
            print(f"[{region}] WARNING: no auction houses returned.", file=sys.stderr)
            continue

        region_manifest: Dict[str, Any] = dict(manifest_regions.get(region) or {})

        for house_id in sorted(houses.keys()):
            hinfo = houses[house_id]
            slug, label, ruleset, faction = slugify_house(house_id, hinfo.get("name"))
            state_path = state_dir / region / f"{slug}.json.gz"
            market_path = out_dir / region / f"{slug}.json"
            state = load_gzip_json(state_path)

            reg_url = ensure_namespace(hinfo["href"], ns)
            prev_reg_lm = state.get("last_modified")
            prev_comm_href = state.get("comm_href")
            prev_comm_lm = state.get("comm_last_modified")

            try:
                reg_res = client.get_json(reg_url, if_modified_since=prev_reg_lm, expected_region=region)
            except Exception as exc:
                print(f"[{region}/{slug}] WARNING: regular fetch failed: {exc}", file=sys.stderr)
                continue

            if reg_res.status == 304 and market_path.exists():
                # Only treat the market as unchanged if commodities are also unchanged (or absent).
                comm_unchanged = True
                if prev_comm_href:
                    try:
                        probe = client.get_json(
                            ensure_namespace(prev_comm_href, ns),
                            if_modified_since=prev_comm_lm,
                            expected_region=region,
                        )
                        comm_unchanged = (probe.status == 304)
                    except Exception as exc:
                        print(f"[{region}/{slug}] WARNING: commodities probe failed: {exc}", file=sys.stderr)
                        continue
                if comm_unchanged:
                    any_success = True
                    print(f"[{region}/{slug}] unchanged (304 Not Modified)")
                    continue
                # Commodities changed while regular auctions stayed 304; fetch full regular list to merge cleanly.
                try:
                    reg_res = client.get_json(reg_url, expected_region=region)
                except Exception as exc:
                    print(f"[{region}/{slug}] WARNING: full regular refetch failed: {exc}", file=sys.stderr)
                    continue

            if reg_res.status != 200 or not reg_res.data:
                continue

            regular_auctions = reg_res.data.get("auctions") or []
            commodity_auctions: List[Dict[str, Any]] = []
            comm_href = (reg_res.data.get("commodities") or {}).get("href")
            comm_lm: Optional[str] = None
            if comm_href:
                try:
                    comm_res = client.get_json(ensure_namespace(comm_href, ns), expected_region=region)
                    if comm_res.status == 200 and comm_res.data:
                        commodity_auctions = comm_res.data.get("auctions") or []
                        comm_lm = comm_res.last_modified
                    elif comm_res.status != 404:
                        print(
                            f"[{region}/{slug}] WARNING: commodities returned HTTP {comm_res.status}; "
                            "keeping previous complete snapshot.",
                            file=sys.stderr,
                        )
                        continue
                except Exception as exc:
                    print(
                        f"[{region}/{slug}] WARNING: commodities fetch failed ({exc}); "
                        "keeping previous complete snapshot.",
                        file=sys.stderr,
                    )
                    continue

            if not regular_auctions and not commodity_auctions:
                # Empty house (e.g., unopened Hardcore); omit until active.
                print(f"[{region}/{slug}] empty (0 listings), skipping")
                continue

            snapshot, stats = aggregate_auctions(regular_auctions, commodity_auctions)
            public_items = update_history_state(state, snapshot, now_ts)
            if not public_items:
                continue

            if reg_res.last_modified:
                state["last_modified"] = reg_res.last_modified
            if comm_href:
                state["comm_href"] = comm_href
            if comm_lm:
                state["comm_last_modified"] = comm_lm
            save_gzip_json(state_path, state)

            payload = {
                "v": SCHEMA_VERSION,
                "r": region,
                "m": slug,
                "h": house_id,
                "u": now_ts,
                "n": len(public_items),
                "i": public_items,
            }
            save_json(market_path, payload)

            region_manifest[slug] = {
                "label": label,
                "ruleset": ruleset,
                "faction": faction,
                "house": house_id,
                "u": now_ts,
                "n": len(public_items),
            }
            total_updated += 1
            any_success = True
            print(
                f"[{region}/{slug}] house={house_id} items={len(public_items)} "
                f"reg={stats['regular_count']} comm={stats['commodity_count']} "
                f"bonus={stats['bonus_list_auctions']}"
            )

        if region_manifest:
            manifest_regions[region] = region_manifest
        print(f"[{region}] done in {time.time() - t0:.1f}s")

    if not any_success:
        print("ERROR: no regions updated successfully.", file=sys.stderr)
        return 1

    save_json(
        index_path,
        build_manifest_payload(
            now_ts,
            manifest_regions,
            app_version=app_version,
            prev_manifest=prev_index,
        ),
    )
    print(f"Published manifest ({total_updated} markets refreshed).")
    return 0


def main(argv: List[str]) -> int:
    out_dir = Path(argv[1]) if len(argv) > 1 else Path("dist/data")
    state_dir = Path(argv[2]) if len(argv) > 2 else out_dir / "_state"
    regions_env = os.environ.get("PUBLISH_REGIONS", "").strip()
    regions = tuple(r.strip().lower() for r in regions_env.split(",") if r.strip()) if regions_env else REGIONS
    app_version = os.environ.get("LATEST_APP_VERSION", "").strip() or None
    return publish_all(out_dir, state_dir, regions=regions, app_version=app_version)


if __name__ == "__main__":
    sys.exit(main(sys.argv))
