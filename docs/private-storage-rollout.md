# Schink storage rollout

Keep this change local until the owner approves each production operation. A push to main can lead to automatic deployment and SQL execution at 00:00 UTC. Check [the deployment workflow](automatic-web-deploy.md) first. Confirm a restorable database recovery point and retain the last working application package and configuration.

## 1. Stage private media before deploying

1. Create a separate R2 bucket in the same account. Leave its managed public URL and custom domains disabled and verify no public Worker exposes it. Leave the original bucket and its public artwork, blog video, resource and store URLs in place. Check the existing R2 credential has the minimum required access to both buckets. Keep credentials in the configured secret store.
2. Configure CORS on the private bucket for the site's actual trusted origins, including the admin upload origin. Check GET, HEAD, Range, Content-Type and PUT for signed requests. Verify that video seeking, byte ranges and browser uploads work. CORS alone does not protect a publicly accessible bucket.
3. Pause story and character media edits for the final copy through verification and rollback window. Normal listening and account activity can continue. Use the SQL at the top of [the migration tool](../scripts/migrate_story_media.py) through the project-scoped `supabase_shink` connector. Store only the JSON array in a local private file under ignored `output/`. Include all statuses, both free and subscriber media, video and character clips. Recheck the counts against live data. The initial inventory contained 468 distinct references.
4. In a local virtual environment with boto3 1.36 or newer in the 1.x series, load the existing CloudflareR2 settings and the proposed `CloudflareR2__PrivateMediaBucketName` into the process. Do not change the site's public bucket or base URL. Run the read-only plan. With approval for copying, run copy and then verify. Do not publish the manifest, object keys, signed links or the retirement plan.

```sh
python3 scripts/migrate_story_media.py --manifest output/media.json
python3 scripts/migrate_story_media.py --manifest output/media.json --copy \
  --confirmed-private-bucket "$CloudflareR2__PrivateMediaBucketName"
python3 scripts/migrate_story_media.py --manifest output/media.json --verify \
  --confirmed-private-bucket "$CloudflareR2__PrivateMediaBucketName"
```

Stop if any source is missing, verification fails, or an uploaded test object is accessible without authorization. Confirm existing media references have not changed since the final manifest. Use a harmless test object for the access check. A successful signature alone does not establish that the object exists or is private.

## 2. Apply server-compatible SQL first

Use only the Schink project. Check both migration histories by file name in `supabase_migrations.shink_action_migrations` and version and name in `supabase_migrations.schema_migrations`. Check the live function still matches the previous renewal trigger before replacing it. Apply these two migrations in order with explicit approval.

- [Restrict account and billing access](../Shink/Database/migrations/20261230100000_restrict_account_billing_access.sql) keeps server access and the existing owner-scoped profile and notification operations. The application uses the server secret for these tables. An independent client using direct Supabase queries must select only permitted fields.
- [Support mixed receipt formats](../Shink/Database/migrations/20261230101000_paystack_receipt_fingerprints.sql) keeps the existing trigger and unique index. It accepts original and fingerprinted Paystack authorizations when checking evidence for the same renewal. Leave this compatibility function installed even during application rollback.

Check server session lookup, public catalogue reads, owned profile edits and billing reads before proceeding. Do not charge a customer to test billing. Existing subscriptions still need provider tokens for recurring payments, cancellations and card updates. Legacy WordPress hashes are needed until each existing user completes migration.

## 3. Switch the server and verify

Set `CloudflareR2__PrivateMediaBucketName` to the verified destination before starting the new build. Keep `CloudflareR2__BucketName` and `CloudflareR2__PublicBaseUrl` pointing to the public assets. The new service signs existing audio, video and character keys in the private bucket without rewriting the catalogue. An empty private bucket setting preserves legacy reads for rollback but blocks new story and character media uploads. Never use the same bucket for both settings.

After an approved deployment, verify on the website and existing iOS and Android builds with test accounts.

- Confirm guest and signed-in free playback, locked subscriber content, paid playback, range seeking, character clips, video and offline download. Confirm existing downloads still play. Check browser markup begins with a signed `/media/audio/{slug}?token=...` URL and protected media redirects are temporary and non-cacheable. Check public artwork and blog video independently.
- Confirm an existing session survives, sign-in and logout work, and profile edits and notifications still load. Check admin access, reporting and existing orders. Monitor permission errors, media 403/404 rates and payment processing errors. Verify scheduled renewals and webhook deduplication using test fixtures and passive monitoring.
- If verification fails while edits remain paused and originals exist, restore the prior application and settings. Keep the compatible SQL. Once private uploads resume or originals are retired, keep the private bucket configured and roll forward with a compatible server. Older code cannot resolve new character clips without that mapping.

## 4. Retire public originals separately

Wait at least four hours from the last old server issuing a link, plus clock skew and any longer known cache or signed-link lifetime. Keep uploads paused while refreshing the manifest and generating the retirement review before resuming edits.

```sh
python3 scripts/migrate_story_media.py --manifest output/media.json \
  --confirmed-private-bucket "$CloudflareR2__PrivateMediaBucketName" \
  --retirement-plan output/retirement.json
```

This repeats content and playback-header verification and produces a local review file. It never deletes objects. Review excluded and unreferenced files, external references, encoded URLs and public assets independently. Obtain explicit approval before retiring any source object. Recheck the source and target versions immediately before retirement, retire only the reviewed originals and purge cached copies on public domains. Check access controls and player behavior again. Disable the original managed development domain only after auditing remaining public dependencies. The media remains publicly exposed until public copies and caches are dealt with.

## 5. Minimize historical data separately

The manual [bounded cleanup](../Shink/Database/maintenance/minimize_historical_storage.sql) is outside the automatic migrations. Confirm retention obligations, recovery point, successful server rollout and explicit approval before using it. It fingerprints duplicated codes, strips sensitive Paystack fields from completed records and failure logs, clears raw Paystack order responses and removes IP and browser details from expired sessions. It leaves active sessions, outstanding jobs, PayFast evidence and reusable subscription credentials alone. Normal update triggers can advance timestamps on orders and recurring charge attempts.

Run one batch at a time with the scoped connection. Stop on errors or unusual latency. Repeat until every update count reaches zero and independently check remaining counts, since locked rows can be skipped. Recheck after old sessions expire and any outstanding jobs finish. Verify recurring amounts, transaction references, access and aggregate recovery reports against their pre-cleanup values. Restoration of removed data requires a backup.

## Local verification

Run `dotnet test Shink.Tests/Shink.Tests.csproj`, `dotnet test Shink.Mobile.Audio.Tests/Shink.Mobile.Audio.Tests.csproj` and `python3 -B -m unittest scripts.tests.test_migrate_story_media`. Run each SQL fixture once in its own fresh local PostgreSQL database using a Unix socket, with the standard postgres role present. Never use the production database for these fixtures.

| SQL fixture in Shink/Database/tests | Disposable database |
| --- | --- |
| account_billing_access.sql | shink_account_access_regression |
| paystack_fingerprint_reconciliation.sql | shink_paystack_receipts_regression |
| historical_storage.sql | shink_storage_regression |
