#!/usr/bin/env python3
"""Stage Schink story media in a separate private R2 bucket before cutover.

Use a virtual environment with boto3>=1.36,<2. Load the app's CloudflareR2__
environment settings from the credential store. The source needs List/Get and
the destination needs List/Get plus Put for --copy. This script never creates
buckets, changes access, deletes objects, edits database rows or switches reads.

Freeze media edits during the final pass. Use supabase_shink to run this read-only
query, saving only the manifest array to an ignored path such as output/media.json.
Keep all statuses and both free and paid stories. Never publish this manifest.

    with refs as (
        select 'audio' as kind, audio_bucket as bucket, audio_object_key as object_key
        from public.stories where audio_provider = 'r2'
        union all
        select 'video', video_bucket, video_object_key
        from public.stories where video_object_key is not null
        union all
        select 'character', null, clip->>'audio_object_key'
        from public.story_characters, lateral jsonb_array_elements(audio_clips) clip
        where lower(btrim(clip->>'audio_provider')) = 'r2'
    )
    select json_agg(m) as manifest from (
        select refs.*, exists (
            select 1 from public.blog_posts b
            where strpos(lower(replace(concat_ws(' ', b.content_html, b.content_markdown,
                b.featured_image_url), '%20', ' ')),
                lower(replace(regexp_replace(split_part(refs.object_key, '?', 1),
                    '^.*/', ''), '%20', ' '))) > 0
        ) as blog_referenced from refs
    ) m;

Run with --manifest output/media.json for a read-only inventory. Independently
confirm the destination has no enabled r2.dev or custom domains and no public
Worker routes. S3 credentials cannot attest to this. After approval run --copy
and separately --verify, each with --confirmed-private-bucket NAME. Both read
full objects. Copy stages one file at a time on local temporary storage, so use
an encrypted volume. Verification covers bytes and playback headers for this
manifest snapshot only. Unreferenced promo files and artwork stay untouched.

After cutover, run --retirement-plan output/retirement.json instead of --verify
with a fresh manifest and the same private-bucket confirmation. This repeats
verification and writes a local review list only. The blog filename check is
conservative and may miss encoded, external or indirect links. Independently
review public references and wait for old signed URLs to expire. Recheck live
ETags before any separately approved retirement. R2's S3 documentation does
not specify atomic If-Match for DeleteObject, so there is no deletion mode.
"""

import argparse
from collections import Counter
from contextlib import closing
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tempfile
from urllib.parse import unquote, urlsplit


OUTPUT_DIR = Path(__file__).resolve().parents[1] / "output"
MEDIA_SUFFIXES = (".mp3", ".mpeg", ".m4a", ".wav", ".ogg", ".mp4", ".webm")


class Stop(Exception):
    """An operator-safe error containing no URL, credentials or object name."""


def host(value):
    if not value:
        return None
    url = urlsplit(value if "://" in value else "https://" + value)
    if url.scheme != "https" or not url.hostname or url.username or url.password:
        raise Stop("Invalid public bucket host.")
    return url.hostname


def normalize_key(row, source, account, public_url):
    # Match CloudflareR2StoryMediaStorageService, including legacy host-based
    # bucket references. A manifest URL never becomes a network endpoint.
    bucket = (row.get("bucket") or "").strip()
    if bucket and bucket != source and "." not in bucket:
        raise Stop("Unexpected source bucket. Check the catalog and deployment phase.")
    key = (row.get("object_key") or "").strip()
    if "://" in key:
        url = urlsplit(key)
        api = f"{account}.r2.cloudflarestorage.com"
        allowed = {api, f"{source}.{api}", host(public_url), host(bucket)}
        if url.scheme != "https" or not url.hostname or url.hostname not in allowed or url.username or url.password:
            raise Stop("Unexpected absolute media reference.")
        key = unquote(url.path, errors="strict").lstrip("/")
        if url.hostname == api:
            if not key.startswith(source + "/"):
                raise Stop("Wrong bucket in path-style media reference.")
            key = key[len(source) + 1:]
    parts = [p.strip() for p in key.replace("\\", "/").split("/") if p.strip()]
    if not parts or any(p in {".", ".."} for p in parts):
        raise Stop("Missing or ambiguous object key.")
    return "/".join(parts)


def media_keys(rows, source, account, public_url):
    if not isinstance(rows, list) or not rows:
        raise Stop("Expected a nonempty manifest array.")
    keys = {}
    counts = Counter()
    for index, row in enumerate(rows, 1):
        if not isinstance(row, dict) or row.get("kind") not in ("audio", "video", "character"):
            raise Stop(f"Invalid manifest entry {index}.")
        try:
            keys.setdefault(normalize_key(row, source, account, public_url), index)
        except Stop as exc:
            raise Stop(f"Manifest entry {index}. {exc}") from exc
        counts[row["kind"]] += 1
    print(f"References: audio={counts['audio']} video={counts['video']} "
          f"character={counts['character']} unique={len(keys)}")
    return keys


def inventory(client, bucket):
    pages = client.get_paginator("list_objects_v2").paginate(Bucket=bucket)
    return {obj["Key"]: obj for page in pages for obj in page.get("Contents", [])}


def read_media(client, bucket, entry, output=None):
    response = client.get_object(Bucket=bucket, Key=entry["Key"], IfMatch=entry["ETag"])
    digest = hashlib.sha256()
    length = 0
    with closing(response["Body"]) as body:
        while chunk := body.read(1024 * 1024):
            if output is not None:
                output.write(chunk)
            digest.update(chunk)
            length += len(chunk)
    if length != entry["Size"]:
        raise Stop("Object size changed or download was incomplete. Refresh the inventory.")
    headers = {k: response[k] for k in ("ContentType", "ContentEncoding", "ContentLanguage",
                                       "ContentDisposition") if k in response}
    return digest.digest(), headers


def migrate(client, source, target, keys, mode):
    if mode not in {"plan", "copy", "verify"} or not keys:
        raise Stop("Expected a migration mode and at least one reference.")
    if source != "schink-stories" or source == target or not re.fullmatch(r"[a-z0-9][a-z0-9-]{1,61}[a-z0-9]", target):
        raise Stop("Expected schink-stories and a distinct private R2 bucket.")
    originals = inventory(client, source)
    staged = inventory(client, target)
    missing = keys.keys() - originals.keys()
    new = keys.keys() - staged.keys()
    extras = sum(k.lower().endswith(MEDIA_SUFFIXES)
                 for k in originals.keys() - keys)
    print(f"Missing source={len(missing)} pending={len(new)} "
          f"unreferenced media by extension (review separately)={extras}")
    if missing:
        first = min(keys[k] for k in missing)
        raise Stop(f"Missing source media starting at manifest entry {first}.")
    for key, index in keys.items():
        size = originals[key]["Size"]
        if not 0 < size <= 5_000_000_000:
            raise Stop(f"Manifest entry {index} is empty or too large for single-part upload.")
        if key in staged and staged[key]["Size"] != size:
            raise Stop(f"Different destination size for entry {index}. No overwrites allowed.")
    if mode == "plan":
        print("Read-only plan. No content verification performed.")
        return
    if new and mode == "verify":
        raise Stop("Incomplete destination. Do not switch reads.")

    # Validate existing entries first. Never trust ETag equality for multipart
    # content. Pin each download to the version observed during inventory.
    verified = {}
    for key in sorted(keys.keys() - new):
        digest, headers = read_media(client, source, originals[key])
        if (digest, headers) != read_media(client, target, staged[key]):
            raise Stop(f"Bytes or playback headers differ for entry {keys[key]}. No overwrites allowed.")
        if mode == "verify":
            verified[key] = {"key": key, "source_etag": originals[key]["ETag"],
                             "private_etag": staged[key]["ETag"], "bytes": originals[key]["Size"],
                             "sha256": digest.hex()}

    if mode == "copy":
        for key in sorted(new):
            with tempfile.TemporaryFile() as body:
                expected = read_media(client, source, originals[key], body)
                body.seek(0)
                # Conditional PUT prevents a race with a new upload to this key.
                result = client.put_object(Bucket=target, Key=key, Body=body, IfNoneMatch="*",
                                           CacheControl="private, no-store", **expected[1])
            entry = dict(originals[key], ETag=result["ETag"])
            if read_media(client, target, entry) != expected:
                raise Stop(f"Copy failed verification for entry {keys[key]}. Do not switch reads.")
    print(f"Verified SHA-256 and playback headers for {len(keys)} objects.")
    if mode == "verify":
        return verified


def retirement_plan(path, rows, verified, source, target, account, public_url):
    if path.parent.resolve() != OUTPUT_DIR or path.suffix != ".json" or os.name != "posix":
        raise Stop("Use a new JSON file directly under the ignored output/ directory on macOS or Linux.")
    if not verified:
        raise Stop("Full verification is required.")
    referenced = set()
    excluded = set()
    for row in rows:
        key = normalize_key(row, source, account, public_url)
        referenced.add(key)
        if key not in verified or not isinstance(row.get("blog_referenced"), bool):
            raise Stop("Refresh the manifest using the complete query including blog references.")
        if (row["blog_referenced"] or not key.lower().endswith(MEDIA_SUFFIXES)
                or ("/" in key and not key.lower().startswith(
                    ("uploaded/stories/audio/", "uploaded/stories/video/", "imported/stories/")))):
            excluded.add(key)
    if referenced != verified.keys():
        raise Stop("Manifest does not match the verified inventory.")
    candidates = [verified[key] for key in sorted(referenced - excluded)]
    report = {"review_only": True, "verified_at": datetime.now(timezone.utc).isoformat(),
              "source": source, "private": target, "excluded_count": len(excluded),
              "candidates": candidates}
    # Exclusive creation prevents replacing a prior review or following a symlink.
    with open(path, "x", encoding="utf-8", opener=lambda p, flags: os.open(p, flags, 0o600)) as stream:
        json.dump(report, stream, indent=2)
    print(f"Review candidates={len(candidates)} excluded={len(excluded)}. No source objects changed.")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--manifest", type=Path, required=True)
    actions = parser.add_mutually_exclusive_group()
    actions.add_argument("--copy", dest="mode", action="store_const", const="copy")
    actions.add_argument("--verify", dest="mode", action="store_const", const="verify")
    actions.add_argument("--retirement-plan", type=Path, help="Reverify and save private review list only.")
    parser.set_defaults(mode="plan")
    parser.add_argument("--confirmed-private-bucket", help="Name checked independently for private access.")
    args = parser.parse_args()
    if args.retirement_plan:
        args.mode = "verify"
    account = os.environ.get("CloudflareR2__AccountId", "").strip()
    source = os.environ.get("CloudflareR2__BucketName", "").strip()
    target = os.environ.get("CloudflareR2__PrivateMediaBucketName", "").strip()
    access = os.environ.get("CloudflareR2__AccessKeyId", "").strip()
    secret = os.environ.get("CloudflareR2__SecretAccessKey", "").strip()
    if not re.fullmatch(r"[a-f0-9]{32}", account) or not access or not secret:
        raise Stop("Check CloudflareR2 account and credential settings.")
    if args.mode != "plan" and args.confirmed_private_bucket != target:
        raise Stop("Independently confirm private access and supply the exact destination name.")
    rows = json.loads(args.manifest.read_text(encoding="utf-8"))
    public_url = os.environ.get("CloudflareR2__PublicBaseUrl")
    keys = media_keys(rows, source, account, public_url)
    try:
        import boto3
        from botocore.config import Config
    except ImportError as exc:
        raise Stop("Install boto3>=1.36,<2 in a virtual environment.") from exc
    client = boto3.client(
        "s3", endpoint_url=f"https://{account}.r2.cloudflarestorage.com", region_name="auto",
        aws_access_key_id=access, aws_secret_access_key=secret,
        config=Config(s3={"addressing_style": "path"}, request_checksum_calculation="when_required",
                      response_checksum_validation="when_required"))
    verified = migrate(client, source, target, keys, args.mode)
    if args.retirement_plan:
        retirement_plan(args.retirement_plan, rows, verified, source, target, account, public_url)


if __name__ == "__main__":
    try:
        main()
    except Stop as error:
        sys.exit(str(error))
    except Exception as error:
        # SDK exception text may include object paths, request URLs or credentials.
        sys.exit(f"Migration stopped ({type(error).__name__}). Check configuration and repeat the plan.")
