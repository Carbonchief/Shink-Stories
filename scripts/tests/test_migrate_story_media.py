import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import migrate_story_media as media


SOURCE = "schink-stories"
TARGET = "private-media"
ACCOUNT = "a" * 32


class Storage:
    """In-memory S3 double. No network, SDK or credentials needed."""

    def __init__(self):
        self.items = {
            SOURCE: {
                "story.mp3": (b"audio", "audio/mpeg"),
                "video.mp4": (b"video", "video/mp4"),
                "promo.mp3": (b"public", "audio/mpeg"),
                "cover.webp": (b"image", "image/webp"),
            },
            TARGET: {},
        }
        self.writes = []
        self.downloads = []

    def get_paginator(self, operation):
        assert operation == "list_objects_v2"
        return self

    def paginate(self, Bucket):
        yield {}
        for key, (data, _) in self.items[Bucket].items():
            yield {"Contents": [{"Key": key, "Size": len(data), "ETag": Bucket + key}]}

    def get_object(self, Bucket, Key, IfMatch):
        assert IfMatch == Bucket + Key
        self.downloads.append((Bucket, Key))
        data, mime = self.items[Bucket][Key]
        return {"Body": io.BytesIO(data), "ContentType": mime, "ContentLanguage": "af"}

    def put_object(self, Bucket, Key, Body, IfNoneMatch, CacheControl, ContentType, ContentLanguage):
        assert Bucket == TARGET and IfNoneMatch == "*" and Key not in self.items[TARGET]
        assert CacheControl == "private, no-store" and ContentLanguage == "af"
        self.writes.append(Key)
        self.items[TARGET][Key] = Body.read(), ContentType
        return {"ETag": Bucket + Key}


class MigrationTests(unittest.TestCase):
    def setUp(self):
        self.log = io.StringIO()
        output = contextlib.redirect_stdout(self.log)
        output.__enter__()
        self.addCleanup(output.__exit__, None, None, None)
        self.client = Storage()
        self.keys = {"story.mp3": 1, "video.mp4": 2}

    def run_action(self, mode):
        media.migrate(self.client, SOURCE, TARGET, self.keys, mode)

    def test_legacy_hosts_paths_and_character_references_are_deduplicated(self):
        api = f"{ACCOUNT}.r2.cloudflarestorage.com"
        rows = [
            {"kind": "audio", "bucket": "old.example", "object_key": "https://old.example/a%20b.mp3"},
            {"kind": "audio", "bucket": SOURCE, "object_key": f"https://{api}/{SOURCE}/a%20b.mp3"},
            {"kind": "character", "bucket": None, "object_key": "https://media.example/a%20b.mp3"},
            {"kind": "character", "bucket": None, "object_key": r" /legacy//clip\name.mp3 "},
            {"kind": "video", "bucket": SOURCE, "object_key": f"https://{SOURCE}.{api}/video.mp4"},
        ]
        keys = media.media_keys(rows, SOURCE, ACCOUNT, "https://media.example")
        self.assertEqual(keys, {"a b.mp3": 1, "legacy/clip/name.mp3": 4, "video.mp4": 5})

    def test_reject_unexpected_media_references(self):
        for bucket, key in [(SOURCE, "../story.mp3"), (SOURCE, "https://unrelated.example/a"),
                            (SOURCE, ""), (TARGET, "story.mp3"), (SOURCE, "http://media.example/a"),
                            (SOURCE, "https://media.example/%2E%2E/a")]:
            with self.subTest(key=key), self.assertRaises(media.Stop):
                media.normalize_key({"bucket": bucket, "object_key": key}, SOURCE, ACCOUNT, "media.example")
        with self.assertRaises(media.Stop):
            media.media_keys([], SOURCE, ACCOUNT, None)

    def test_copy_requires_independent_private_destination_confirmation(self):
        settings = {"CloudflareR2__AccountId": ACCOUNT, "CloudflareR2__BucketName": SOURCE,
                    "CloudflareR2__PrivateMediaBucketName": TARGET,
                    "CloudflareR2__AccessKeyId": "test", "CloudflareR2__SecretAccessKey": "test"}
        with patch.dict(media.os.environ, settings), patch.object(
                sys, "argv", ["script", "--manifest", "unused.json", "--copy"]), self.assertRaises(media.Stop):
            media.main()
        with self.assertRaises(media.Stop):
            media.migrate(self.client, SOURCE, SOURCE, self.keys, "copy")

    def test_inventory_only_default_and_incomplete_verification_are_read_only(self):
        self.run_action("plan")
        with self.assertRaises(media.Stop):
            self.run_action("verify")
        self.assertFalse(self.client.downloads)
        self.assertFalse(self.client.writes)
        self.assertNotIn("story.mp3", self.log.getvalue())
        self.assertIn("review separately)=1", self.log.getvalue())

    def test_copy_verifies_every_key_skips_unreferenced_media_and_is_idempotent(self):
        original = dict(self.client.items[SOURCE])
        self.run_action("copy")
        self.assertEqual(self.client.downloads, [(b, k) for k in sorted(self.keys) for b in [SOURCE, TARGET]])
        self.run_action("copy")
        self.run_action("verify")
        self.assertEqual(self.client.writes, sorted(self.keys))
        self.assertEqual(self.client.items[SOURCE], original)
        self.assertEqual(self.client.items[TARGET], {k: original[k] for k in self.keys})

    def test_existing_mismatches_block_all_writes(self):
        for item in [(b"shorter?", "audio/mpeg"), (b"other", "audio/mpeg"), (b"audio", "text/html")]:
            self.client.items[TARGET]["story.mp3"] = item
            with self.subTest(item=item), self.assertRaises(media.Stop):
                self.run_action("copy")
        self.assertFalse(self.client.writes)

    def test_missing_or_empty_sources_block_all_writes(self):
        self.keys["unknown.mp3"] = 3
        with self.assertRaisesRegex(media.Stop, "entry 3"):
            self.run_action("copy")
        self.client.items[SOURCE]["unknown.mp3"] = b"", "audio/mpeg"
        with self.assertRaises(media.Stop):
            self.run_action("copy")
        self.assertFalse(self.client.writes)

    def test_newly_uploaded_corrupt_destination_stops_before_next_key(self):
        original = self.client.put_object

        def corrupt(**kwargs):
            result = original(**kwargs)
            self.client.items[TARGET][kwargs["Key"]] = b"other", "audio/mpeg"
            return result

        self.client.put_object = corrupt
        with self.assertRaises(media.Stop):
            self.run_action("copy")
        self.assertEqual(self.client.writes, ["story.mp3"])

    def test_retirement_plan_includes_only_verified_signed_media_and_protects_shared_references(self):
        rows = [
            {"kind": "audio", "object_key": "story.mp3", "blog_referenced": False},
            {"kind": "character", "object_key": "uploaded/stories/audio/clip.mp3", "blog_referenced": False},
            {"kind": "video", "object_key": "video.mp4", "blog_referenced": False},
            {"kind": "video", "object_key": "video.mp4", "blog_referenced": True},
            {"kind": "video", "object_key": "uploaded/blog/video/public.mp4", "blog_referenced": False},
            {"kind": "audio", "object_key": "cover.webp", "blog_referenced": False},
            {"kind": "audio", "object_key": "imported/non-story-audio/promo.mp3", "blog_referenced": False},
        ]
        keys = media.media_keys(rows, SOURCE, ACCOUNT, None)
        for key in keys:
            self.client.items[SOURCE].setdefault(key, (b"clip", "audio/mpeg"))
        self.client.items[TARGET] = dict(self.client.items[SOURCE])
        verified = media.migrate(self.client, SOURCE, TARGET, keys, "verify")
        with tempfile.TemporaryDirectory() as temp, patch.object(media, "OUTPUT_DIR", Path(temp).resolve()):
            path = Path(temp) / "review.json"
            media.retirement_plan(path, rows, verified, SOURCE, TARGET, ACCOUNT, None)
            self.assertEqual(path.stat().st_mode & 0o777, 0o600)
            report = json.loads(path.read_text())
            self.assertTrue(report["review_only"])
            self.assertEqual(report["excluded_count"], 4)
            self.assertEqual([r["key"] for r in report["candidates"]], ["story.mp3", "uploaded/stories/audio/clip.mp3"])
            self.assertEqual(report["candidates"][0]["source_etag"], SOURCE + "story.mp3")
            self.assertEqual(report["candidates"][0]["private_etag"], TARGET + "story.mp3")
            with self.assertRaises(FileExistsError):
                media.retirement_plan(path, rows, verified, SOURCE, TARGET, ACCOUNT, None)
        self.assertEqual(self.client.writes, [])
        self.assertNotIn("story.mp3", self.log.getvalue())

    def test_retirement_requires_verified_manifest_blog_check_and_restricted_path(self):
        self.client.items[TARGET] = dict(self.client.items[SOURCE])
        verified = media.migrate(self.client, SOURCE, TARGET, self.keys, "verify")
        rows = [{"kind": "audio", "object_key": "story.mp3", "blog_referenced": False},
                {"kind": "video", "object_key": "video.mp4", "blog_referenced": False}]
        with tempfile.TemporaryDirectory() as temp, patch.object(media, "OUTPUT_DIR", Path(temp).resolve()):
            path = Path(temp) / "review.json"
            for refs, entries in [(rows, None), (rows[:1], verified), (rows, {"story.mp3": {}}),
                                  ([{"kind": "audio", "object_key": "story.mp3"}], verified)]:
                with self.assertRaises(media.Stop):
                    media.retirement_plan(path, refs, entries, SOURCE, TARGET, ACCOUNT, None)
            with self.assertRaises(media.Stop):
                media.retirement_plan(path.parent.parent / path.name, rows, verified, SOURCE, TARGET, ACCOUNT, None)
            self.assertFalse(path.exists())


if __name__ == "__main__":
    unittest.main()
