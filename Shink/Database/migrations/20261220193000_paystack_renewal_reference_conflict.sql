-- Legacy renewal charges sometimes created a second subscription keyed by the
-- transaction reference. Retire it in the same transaction as reactivation.
-- Leave the unique index in force if the payment history is inconclusive.
create or replace function public.reconcile_paystack_renewal_reference()
returns trigger
language plpgsql
security invoker
set search_path = ''
as $$
declare
    duplicate public.subscriptions%rowtype;
    charge_id bigint;
    invoice_id bigint;
begin
    select s.* into duplicate
    from public.subscriptions s
    where s.provider = 'paystack' and s.source_system = 'shink_app'
      and s.subscriber_id = new.subscriber_id and s.tier_code = new.tier_code
      and s.provider_token = new.provider_token and s.status = 'active'
      and s.cancelled_at is null and s.provider_payment_id !~ '^SUB_'
      and s.provider_email_token is null and s.discount_code_id is null
      and s.recurring_billing_mode = 'provider_subscription'
      and s.next_renewal_at < new.next_renewal_at
    for update;
    if not found then return new; end if;

    -- Only the webhook processing a new paid period can supersede the old row.
    if not exists (
        select from public.subscription_events e
        where e.provider = 'paystack' and e.processing_status = 'processing'
          and e.event_type in ('invoice.create', 'invoice.update') and e.event_status = 'success'
          and e.provider_payment_id = new.provider_payment_id
          and e.provider_transaction_id = new.provider_transaction_id
          and e.payload #>> '{data,transaction,reference}' = new.provider_transaction_id
          and e.payload #>> '{data,subscription,subscription_code}' = new.provider_payment_id
          and e.payload #>> '{data,authorization,authorization_code}' = new.provider_token
          and e.payload #>> '{data,paid}' in ('1', 'true')
          and e.payload #>> '{data,transaction,status}' = 'success'
          and e.payload #>> '{data,transaction,currency}' = 'ZAR'
          and e.payload #> '{data,amount}' = to_jsonb(new.billing_amount_zar * 100)
          and (e.payload #>> '{data,subscription,next_payment_date}')::timestamptz = new.next_renewal_at
    ) then return new; end if;

    -- Require the old charge and the paid invoice to agree on this exact
    -- reference, agreement, card and amount. A shared card alone proves nothing.
    select c.event_id, i.event_id into strict charge_id, invoice_id
    from public.subscription_events c
    join public.subscription_events i on i.provider = c.provider
        and i.provider_transaction_id = c.provider_payment_id
    where c.provider = 'paystack' and c.event_type = 'charge.success'
      and c.subscription_id = duplicate.subscription_id
      and c.provider_payment_id = duplicate.provider_payment_id
      and c.event_status = 'success' and c.processing_status = 'processed'
      and c.payload #>> '{data,reference}' = duplicate.provider_payment_id
      and c.payload #>> '{data,metadata,invoice_action}' in ('create', 'update')
      and c.payload #>> '{data,authorization,authorization_code}' = new.provider_token
      and i.event_type in ('invoice.create', 'invoice.update')
      and i.event_status = 'success' and i.processing_status = 'failed'
      and i.processing_error = 'Could not upsert Paystack subscription record.'
      and i.subscription_id is null and i.provider_payment_id = new.provider_payment_id
      and i.payload #>> '{data,subscription,subscription_code}' = new.provider_payment_id
      and i.payload #>> '{data,transaction,reference}' = duplicate.provider_payment_id
      and i.payload #>> '{data,authorization,authorization_code}' = new.provider_token
      and i.payload #>> '{data,paid}' in ('1', 'true')
      and i.payload #>> '{data,transaction,status}' = 'success'
      and i.payload #>> '{data,transaction,currency}' = 'ZAR'
      and c.payload #>> '{data,currency}' = 'ZAR'
      and i.payload #> '{data,amount}' = c.payload #> '{data,amount}'
      and c.payload #> '{data,amount}' = to_jsonb(duplicate.billing_amount_zar * 100)
      and i.payload #>> '{data,domain}' = c.payload #>> '{data,domain}'
      and i.payload #>> '{data,customer,email}' = c.payload #>> '{data,customer,email}'
    for update of c, i;

    update public.subscriptions
    set status = 'cancelled', cancelled_at = now(), provider_token = null,
        provider_transaction_id = null, authorization_reusable = null
    where subscription_id = duplicate.subscription_id;

    update public.subscription_events
    set subscription_id = new.subscription_id, provider_payment_id = new.provider_payment_id,
        processing_status = 'processed', processing_error = null
    where event_id in (charge_id, invoice_id);
    return new;
exception
    when no_data_found or too_many_rows then
        return new; -- An unresolved conflict will still fail the unique index.
end;
$$;

revoke execute on function public.reconcile_paystack_renewal_reference() from public, anon, authenticated;

create or replace trigger trg_paystack_renewal_reference
before update of status on public.subscriptions
for each row when (
    old.status = 'failed' and new.status = 'active'
    and old.provider = 'paystack' and new.provider = old.provider
    and old.source_system = 'shink_app' and new.source_system = old.source_system
    and old.provider_payment_id ~ '^SUB_' and new.provider_payment_id = old.provider_payment_id
    and new.subscriber_id = old.subscriber_id and new.tier_code = old.tier_code
    and old.cancelled_at is null and new.cancelled_at is null
    and new.provider_token = old.provider_token
    and new.recurring_billing_mode = 'provider_subscription'
    and new.next_renewal_at > now()
)
execute function public.reconcile_paystack_renewal_reference();
