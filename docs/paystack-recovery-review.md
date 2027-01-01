# Paystack recovery review, 31 December 2026

The review matched nine unresolved Schink recoveries with Paystack. Each had one
open agreement, a failed invoice and a matching customer, authorization, amount
and billing period. No successful or pending transaction for these renewals
appeared in the customer transaction lists. Three reserved references still
have no definitive outcome. This snapshot does not authorize collection.

| Accounts | Renewal amounts | Evidence | Action |
| --- | --- | --- | --- |
| 3 | R189 | Expired cards. Paystack could not find the reserved references. | Keep verification active. Ask the merchant to confirm the disposition of each reference with Paystack before any manual intervention. Never clear these references to retry. |
| 3 | R189 | The original payments failed for insufficient funds. The old worker recorded a configuration failure without submitting a retry. | Leave the failed rows out of the automatic queue. An old due date alone cannot schedule a payment. Two of these accounts also have the duplicate records below. |
| 3 | R189 | Paystack confirmed failed retries for a closed account, a fraud-system decline and insufficient funds. | Do not restart the automatic sequence. The first two require a different authorization. The third can use the existing customer recovery flow after fresh checks. |

## Two local duplicates

Two expired R55 story-corner records use payment references as subscription
identifiers. All five historical charges on those records matched successful
invoices on the customers' existing all-stories agreements. These are duplicate
records in Schink. There is no second Paystack agreement to cancel.

At review time the two original agreements had grace periods ending on
2 January 2027 at 12:15 and 20:34 SAST. The current repair requires an open
grace period. After either deadline, recheck the subscription and recovery
state before considering a different correction. Do not override the guard.

The [manual SQL](../Shink/Database/maintenance/retire_paystack_duplicate.sql)
defines a temporary function. It has no default inputs and is outside the migration
directory. No customer identifiers are stored here.

1. Obtain explicit approval for the server rollout and separately for any live record changes. Deploy and verify the checkout code that reads retirement events before changing a record.
2. Refresh the provider and ledger checks for each pair. Verify the owner, single agreement, every linked receipt, current invoice, all transaction outcomes and absence of pending payments. Stop if anything is ambiguous or grace has expired.
3. Supply only the reviewed pair, receipt, recovery and exact row versions in a serializable transaction. The function marks the expired local row cancelled and records a single server-only event. It preserves the real agreement, recovery and payment history.
4. Verify that checkout offers recovery on the original R55 agreement, the duplicate has one retirement event and no new debit, subscription or notice was created by the correction.

The [isolated SQL tests](../Shink/Database/tests/retire_paystack_duplicate.sql)
use a disposable local database. They exercise both legacy and fingerprinted
receipts and the actual one-at-a-time payment reservation function. For worker
behavior see [card updates and recovery](paystack-card-update-recovery.md).
