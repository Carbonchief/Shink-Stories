# Payfast monthly renewal reconciliation

Schink records an ITN with a failed signature and successful server confirmation as a
`signature-validation` failure. The webhook still rejects it. The separate worker
uses the merchant API to check the debit and the stored agreement before restoring
an existing monthly subscription. It cannot initiate charges, change a plan, reopen
a cancelled agreement or send purchase emails.

## Rollout

1. After approval, apply `Shink/Database/migrations/20261228110000_payfast_renewal_reconciliation.sql` to the Schink project. The backend needs the service role. Keep tokens out of reports.
2. Review the pending batch with the aggregate query below. Enabling the worker includes eligible failures from the last 31 days.
3. Deploy the web app with its existing live Payfast settings and background jobs enabled. Set `PayFast__ReconcileRenewals=true` to enable processing. It defaults to off.
4. Check the results after startup and again after ten minutes. Investigate remaining failures against Payfast. Keep the original failure rows for diagnosis. Never retry a debit based on a missing ledger entry.

```sql
select count(distinct subscription_id) as agreements,
       count(distinct provider_transaction_id) as transactions
from public.payfast_renewal_candidates;

select count(*) as reconciled, max(received_at) as latest_original_notification
from public.subscription_events
where provider = 'payfast' and payload->>'verification' = 'payfast_api';
```

The worker checks at most 50 recent rows per pass. Each approved renewal is recorded
once with the original notification time and access through the end of the next
scheduled debit date in South Africa. Unresolved payment recovery cases, first payments,
cancellations and incompatible dates require separate review. Set
`PayFast__ReconcileRenewals=false` to stop new passes. This leaves reconciled events
and access intact.
