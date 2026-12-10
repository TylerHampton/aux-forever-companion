#!/usr/bin/env python3
"""Unit tests for publisher/fetch_prices.py."""

import io
import json
import unittest
import urllib.error
import urllib.request

import fetch_prices
from fetch_prices import (
    BlizzardClient,
    MAX_POINTS,
    _BlizzardSafeRedirectHandler,
    aggregate_auctions,
    compute_market_price,
    compute_weighted_median,
    slugify_house,
    update_history_state,
    validate_blizzard_url,
)


class _FakeResp:
    def __init__(self, body_dict, status=200, headers=None):
        self._raw = json.dumps(body_dict).encode("utf-8")
        self.status = status
        self.headers = headers or {}

    def read(self):
        return self._raw

    def __enter__(self):
        return self

    def __exit__(self, *args):
        return False


class FetchPricesTest(unittest.TestCase):
    def test_market_price_ignores_single_cheap_outlier(self):
        # 1 outlier at 1c + 200 units at 100c: 5% of 201 = 11 units, middle = 6th unit -> 100c
        market, lowest, total = compute_market_price([(1, 1), (100, 200)])
        self.assertEqual(market, 100)
        self.assertEqual(lowest, 1)
        self.assertEqual(total, 201)

    def test_market_price_matches_auxforever_linen_cloth_case(self):
        # Matches docs/price-data.md build 4 check: cheapest 5% middle unit price
        entries = [(23, 296), (24, 300), (30, 1000), (36, 1004)]
        market, lowest, total = compute_market_price(entries)
        self.assertEqual(total, 2600)
        self.assertEqual(lowest, 23)
        # 5% of 2600 = 130, middle = 65 -> falls inside the 296 units at 23c
        self.assertEqual(market, 23)

    def test_weighted_median_favors_recent_days(self):
        # 14 days old at 1000c (weight 0.25), yesterday at 100c (weight 1.0) -> 100c
        usual = compute_weighted_median([(100, 100), (86, 1000)])
        self.assertEqual(usual, 100)

    def test_aggregate_combines_regular_and_commodities_and_skips_bid_only(self):
        regular = [
            {"id": 1, "item": {"id": 8180}, "quantity": 1, "buyout": 1500},
            {"id": 2, "item": {"id": 8180}, "quantity": 1, "bid": 500},  # bid-only
            {"id": 3, "item": {"id": 4575, "bonus_lists": [12726]}, "quantity": 1, "buyout": 11500},
        ]
        commodities = [
            {"id": 10, "item": {"id": 2589}, "quantity": 50, "unit_price": 23},
            {"id": 11, "item": {"id": 2589}, "quantity": 150, "unit_price": 25},
        ]
        prices, stats = aggregate_auctions(regular, commodities)
        self.assertEqual(stats["bid_only_skipped"], 1)
        self.assertEqual(stats["bonus_list_auctions"], 1)
        self.assertEqual(prices[8180], (1500, 1500, 1))
        self.assertEqual(prices[2589], (23, 23, 200))

    def test_history_state_rolls_days_keeps_14_and_forgets_old(self):
        state = {}
        day1 = 20000 * 86400 + 3600
        out1 = update_history_state(state, {2589: (25, 22, 100), 9999: (500, 500, 1)}, day1)
        # Day 1: usual equals today's market, complete days = 1
        self.assertEqual(out1["2589"], [25, 22, 25, 100, 1])

        # Day 2: price crashes to 10c today; usual stays anchored at yesterday's 25c, days = 2
        day2 = 20001 * 86400 + 3600
        out2 = update_history_state(state, {2589: (10, 9, 50)}, day2)
        self.assertEqual(out2["2589"], [10, 9, 25, 50, 2])
        # Unseen item 9999 still carries yesterday's price with 0 units today
        self.assertEqual(out2["9999"], [500, 500, 500, 0, 1])

        # Advance 20 days of updates on 2589: caps at MAX_POINTS (14)
        for offset in range(2, 20):
            ts = (20000 + offset) * 86400 + 3600
            out = update_history_state(state, {2589: (30 + offset, 30, 40)}, ts)
        self.assertEqual(len(state["items"]["2589"]["points"]), MAX_POINTS)
        self.assertEqual(out["2589"][4], MAX_POINTS)

        # Jump 100 days later: 9999 (unseen > 90 days) is forgotten
        far_future = (20000 + 120) * 86400 + 3600
        out_far = update_history_state(state, {2589: (40, 40, 10)}, far_future)
        self.assertNotIn("9999", out_far)
        self.assertIn("2589", out_far)

    def test_slugify_known_and_unknown_houses(self):
        self.assertEqual(slugify_house(111, "Alliance Auction House")[0], "normal-alliance")
        self.assertEqual(slugify_house(125, "Blackwater Auction House")[0], "rppvp-neutral")
        slug, label, ruleset, faction = slugify_house(999, "Future Horde House")
        self.assertEqual(slug, "house-999")
        self.assertEqual(faction, "horde")
        self.assertEqual(ruleset, "unknown")
        self.assertIn("999", label)

    def test_client_retries_transient_502_and_refreshes_on_401(self):
        calls = []
        sleeps = []

        def fake_urlopen(req, timeout=60):
            calls.append((req.full_url, req.headers.get("Authorization")))
            if req.full_url.endswith("/token"):
                tok = "tok1" if sum(1 for u, _ in calls if u.endswith("/token")) == 1 else "tok2"
                return _FakeResp({"access_token": tok})
            # First API call -> transient 502
            api_calls = [c for c in calls if not c[0].endswith("/token")]
            if len(api_calls) == 1:
                raise urllib.error.HTTPError(req.full_url, 502, "Bad Gateway", {}, io.BytesIO(b""))
            # Second API call -> 401 triggers token refresh
            if len(api_calls) == 2:
                raise urllib.error.HTTPError(req.full_url, 401, "Unauthorized", {}, io.BytesIO(b""))
            # Third API call uses refreshed tok2 -> 200 OK
            return _FakeResp({"ok": True})

        client = BlizzardClient(
            "cid",
            "csec",
            retry_delays=(1.0, 2.0),
            sleep_fn=sleeps.append,
            urlopen_fn=fake_urlopen,
        )
        res = client.get_json("https://us.api.blizzard.com/data/wow/ruleset/index?namespace=dynamic-forever-us")
        self.assertEqual(res.status, 200)
        self.assertEqual(res.data, {"ok": True})
        self.assertEqual(sleeps, [1.0])
        self.assertEqual(calls[-1][1], "Bearer tok2")

    def test_validate_blizzard_url_accepts_official_and_blocks_others(self):
        good = "https://us.api.blizzard.com/data/wow/auctions/111?namespace=dynamic-forever-us"
        self.assertEqual(validate_blizzard_url(good), good)
        self.assertEqual(validate_blizzard_url(good, region="us"), good)

        bad_urls = [
            "http://us.api.blizzard.com/data/wow/auctions/111",
            "https://attacker.example/steal",
            "https://us.api.blizzard.com.attacker.example/data/wow/auctions/111",
            "https://us.api.blizzard.com@attacker.example/data/wow/auctions/111",
            "https://us.api.blizzard.com:8443/data/wow/auctions/111",
        ]
        for url in bad_urls:
            with self.assertRaises(ValueError):
                validate_blizzard_url(url)

        with self.assertRaises(ValueError):
            validate_blizzard_url("https://eu.api.blizzard.com/data/wow/auctions/111", region="us")

    def test_client_refuses_non_blizzard_url_without_fetching_token(self):
        calls = []

        def fake_urlopen(req, timeout=60):
            calls.append(req.full_url)
            return _FakeResp({"access_token": "should-never-be-fetched"})

        client = BlizzardClient("cid", "csec", urlopen_fn=fake_urlopen)
        with self.assertRaises(ValueError):
            client.get_json("https://attacker.example/steal-token")
        with self.assertRaises(ValueError):
            client.get_json("https://eu.api.blizzard.com/data/wow/auctions/111", expected_region="us")
        self.assertEqual(calls, [])

    def test_redirect_handler_blocks_off_host_and_downgrade_redirects(self):
        handler = _BlizzardSafeRedirectHandler()
        orig = urllib.request.Request("https://us.api.blizzard.com/data/wow/auctions/111")
        with self.assertRaises(urllib.error.HTTPError):
            handler.redirect_request(orig, io.BytesIO(b""), 302, "Found", {}, "https://attacker.example/steal")
        with self.assertRaises(urllib.error.HTTPError):
            handler.redirect_request(orig, io.BytesIO(b""), 302, "Found", {}, "http://us.api.blizzard.com/downgrade")

    def test_manifest_app_version_helpers(self):
        self.assertEqual(fetch_prices.normalize_app_version("1.0.3"), "1.0.3")
        self.assertEqual(fetch_prices.normalize_app_version(" v1.0.10 "), "1.0.10")
        self.assertIsNone(fetch_prices.normalize_app_version(""))
        self.assertIsNone(fetch_prices.normalize_app_version("1.0"))
        self.assertIsNone(fetch_prices.normalize_app_version("1.0.3-beta"))
        self.assertIsNone(fetch_prices.normalize_app_version(None))

        payload = fetch_prices.build_manifest_payload(1796026500, {"us": {}}, app_version="v1.0.3")
        self.assertEqual(payload["app_version"], "1.0.3")
        self.assertEqual(payload["v"], 1)

        # Fallback preserves valid previous app_version when env is unset, while rejecting unsafe values.
        preserved = fetch_prices.build_manifest_payload(1796026500, {}, app_version="", prev_manifest={"app_version": "1.0.2"})
        self.assertEqual(preserved["app_version"], "1.0.2")
        bad_prev = fetch_prices.build_manifest_payload(1796026500, {}, app_version="bad", prev_manifest={"app_version": "evil/1"})
        self.assertNotIn("app_version", bad_prev)


if __name__ == "__main__":
    unittest.main()
