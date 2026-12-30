# Promo code gift emails

In **Admin → Settings → Codes**, open a code, select **Email a gift**, find an enabled PDF by title, filename or category and choose **Save code**. A gift icon identifies configured codes. Subcodes have their own selection. **Remove gift** and save to stop awarding the PDF on future redemptions.

Use a resource available to every linked plan. The email contains its title and a link to the protected download. Anyone signed out goes through sign-in first. The usual plan and document checks still apply when opening the link. Keep the PDF enabled and its access requirements compatible for the duration of the offer.

## Activation

1. Apply [the migration](../Shink/Database/migrations/20261230110000_promo_gift_emails.sql) before deploying the updated website. Existing codes have no gift by default. No previous redemptions are imported.
2. Confirm the sending account and publish the [HTML](../resend-templates/shink-promo-gift.html) and [plain text](../resend-templates/shink-promo-gift.txt) as one Resend template. Use alias `shink-promo-gift`, subject **Jou geskenk van Schink Stories** and three required string variables, `GIFT_TITLE_HTML`, `GIFT_TITLE_TEXT` and `DOWNLOAD_URL`.
3. Check `Site:PublicBaseUrl`, the configured Resend sender, and the pending queue before enabling delivery. Set `Resend__Templates__PromoGiftTemplateId` to the published alias or ID. The website worker requires `BackgroundJobs:Enabled`. A blank template ID pauses processing. Gifts awarded during a pause wait for the worker to resume.

## Delivery

The database records one gift per subscriber and code. A successful free-access redemption or the initial discounted Paystack activation creates the record. This also covers eligible signed-in redemptions. A preview, unfinished checkout, recurring charge or imported redemption does not trigger an email. Existing welcome and payment emails are unchanged.

The queue stores the chosen document ID, title and recipient at redemption. Changing the code later leaves queued gifts intact. The worker checks the current subscriber address and document availability before claiming. Resend receives one recipient and the published template. Each retry uses the same gift ID as its idempotency key. Keep the template ID, sender and public URL stable during retries.

The worker polls every 30 seconds. A five-minute lease prevents concurrent sends. Processing stops after six attempts or 23 hours from first claim. A provider ID means Resend accepted the request. For mailbox delivery, check the provider's delivery events. Check provider history before retrying an ambiguous send.

Use this read-only query to review the queue without exposing recipient addresses.

```sql
select case when sent_at is not null then 'accepted'
            when failed_at is not null then 'failed'
            when lease_id is not null and available_at > now() then 'sending'
            else 'waiting' end as state,
       last_error_code, count(*) as gifts
from public.promo_gift_emails
group by 1, 2;
```

## Local verification

Run `dotnet test Shink.Tests/Shink.Tests.csproj --filter "FullyQualifiedName~PromoGift|FullyQualifiedName~DiscountGift"`. The delivery tests use simulated HTTP responses. The [SQL regression](../Shink/Database/tests/promo_gift_emails.sql) runs only in an empty disposable local PostgreSQL database over a Unix socket.
