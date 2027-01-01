-- Manual only. Loading this file defines a session-local function and changes no rows.
-- First confirm at Paystack that this transaction belongs to the specified agreement,
-- it is the only renewing agreement, and this renewal has no paid or pending charge.
-- After explicit approval and deployment of the server that checks retirement events,
-- run in one session. Only the expired local row and its audit event are written.
--   begin isolation level serializable;
--   set local statement_timeout = '10s';
--   select pg_temp.retire_paystack_duplicate(...);  -- one call per reviewed pair
--   commit;
-- Supply the IDs, references and exact updated_at values from the reviewed snapshot.
-- On any conflict roll back and repeat the checks. Never derive a batch from matching cards.
create or replace function pg_temp.retire_paystack_duplicate(
    p_subscriber_id uuid, p_duplicate_id uuid, p_charge_reference text, p_charge_transaction_id text,
    p_canonical_id uuid, p_agreement_code text, p_recovery_id uuid, p_charge_event_id bigint,
    p_duplicate_updated_at timestamptz, p_canonical_updated_at timestamptz, p_recovery_updated_at timestamptz)
returns bigint language plpgsql security invoker set search_path = '' set lock_timeout = '2s' as $$
declare
    owner_email text;
    duplicate public.subscriptions%rowtype;
    debt public.subscription_payment_recoveries%rowtype;
    receipt public.subscription_events%rowtype;
    marker_id bigint;
begin
    if current_setting('transaction_isolation') <> 'serializable'
       or has_any_column_privilege('anon', 'public.subscription_events', 'select,insert,update')
       or has_any_column_privilege('authenticated', 'public.subscription_events', 'select,insert,update')
       or not exists (select from pg_roles where rolname = current_user and (rolbypassrls or rolsuper)) then
        raise exception 'Requires a serializable transaction and server-only access to billing events';
    end if;

    -- Lock the account and all of its rows, including rows that could become active.
    select email into strict owner_email from public.subscribers
     where subscriber_id = p_subscriber_id and disabled_at is null
       and email !~* '^(deleted|archived)[+]'
     for update nowait;
    perform from public.subscriptions where subscriber_id = p_subscriber_id
        order by subscription_id for update nowait;
    select s.* into strict duplicate from public.subscriptions s
     where s.subscription_id = p_duplicate_id and s.subscriber_id = p_subscriber_id
       and s.updated_at = p_duplicate_updated_at and s.status = 'active' and s.cancelled_at is null
       and s.provider = 'paystack' and s.source_system = 'shink_app'
       and s.recurring_billing_mode = 'provider_subscription' and s.discount_code_id is null
       and s.tier_code = 'story_corner_monthly' and s.billing_amount_zar = 55
       and s.next_renewal_at < now() and s.next_renewal_at > s.subscribed_at
       and s.provider_payment_id = p_charge_reference and p_charge_reference ~ '^[A-Za-z0-9._=-]+$'
       and p_charge_reference !~* '^(SUB_|archived|retry-|card-update-retry-|customer-retry-)'
       and s.provider_transaction_id = p_charge_transaction_id and p_charge_transaction_id ~ '^[1-9][0-9]*$'
       and s.provider_email_token is null and nullif(btrim(s.provider_token),'') is not null;
    select r.* into strict debt from public.subscription_payment_recoveries r
      join public.subscriptions s using (subscription_id)
     where s.subscription_id = p_canonical_id and s.subscriber_id = p_subscriber_id
       and s.updated_at = p_canonical_updated_at and s.status = 'active' and s.cancelled_at is null
       and s.provider = 'paystack' and s.recurring_billing_mode = 'provider_subscription'
       and s.source_system = 'shink_app' and s.discount_code_id is null
       and s.tier_code = 'all_stories_monthly' and s.billing_amount_zar = 55
       and s.provider_token = duplicate.provider_token and s.provider_payment_id = p_agreement_code
       and p_agreement_code ~ '^SUB_[A-Za-z0-9]+$'
       and r.recovery_id = p_recovery_id and r.updated_at = p_recovery_updated_at
       and r.provider = 'paystack' and r.provider_payment_id = p_agreement_code
       and r.resolved_at is null and r.resolution is null and r.grace_ends_at > now()
       and r.first_failed_at <= now() and r.first_failed_at > duplicate.subscribed_at
       and r.authorization_retry_status = 'failed' and r.authorization_retry_reference is null
       and r.authorization_retry_paid_through is null and r.emails_scheduled_at is null
       and r.immediate_email_id is null and r.warning_email_id is null and r.suspension_email_id is null
       and r.authorization_retry_error = 'Paystack charge authorization is nog nie volledig opgestel nie.'
     for update of r nowait;

    -- Older charges can share this subscription's provider_payment_id. Only the
    -- transaction ID and receipt reference identify the charge being reviewed.
    select e.* into strict receipt from public.subscription_events e
     where e.provider = 'paystack' and e.event_type = 'charge.success'
       and (e.provider_transaction_id = p_charge_transaction_id or e.payload #>> '{data,id}' = p_charge_transaction_id
            or e.payload #>> '{data,reference}' = p_charge_reference)
     for update nowait;
    if (receipt.event_id = p_charge_event_id and receipt.subscription_id = p_duplicate_id
        and receipt.provider_payment_id = p_charge_reference and receipt.received_at < debt.first_failed_at
        and receipt.event_status = 'success' and receipt.processing_status = 'processed'
        and receipt.payload #>> '{data,reference}' = p_charge_reference
        and receipt.provider_transaction_id = p_charge_transaction_id
        and receipt.payload #>> '{data,id}' = p_charge_transaction_id
        and receipt.payload #>> '{data,metadata,invoice_action}' = 'create'
        and receipt.payload #>> '{data,currency}' = 'ZAR' and receipt.payload #> '{data,amount}' = '5500'::jsonb
        and lower(receipt.payload #>> '{data,customer,email}') = lower(owner_email)
        and receipt.payload #>> '{data,authorization,authorization_code}' in
            (duplicate.provider_token, 'sha256:' || encode(sha256(convert_to(duplicate.provider_token,'UTF8')), 'hex')))
        is not true then
        raise exception 'Historical invoice charge does not match the reviewed pair';
    end if;

    if exists (select from public.subscribers where subscriber_id <> p_subscriber_id and lower(email) = lower(owner_email))
       or exists (select from public.subscriptions s where s.subscriber_id = p_subscriber_id
               and s.subscription_id not in (p_duplicate_id,p_canonical_id)
               and s.tier_code <> 'gratis' and s.status in ('active','pending'))
       or exists (select from public.subscription_payment_recoveries r join public.subscriptions s using (subscription_id)
                  where s.subscriber_id = p_subscriber_id and r.recovery_id <> p_recovery_id and r.resolved_at is null)
       or exists (select from public.subscription_plan_changes where subscriber_id = p_subscriber_id
                  and status not in ('completed','cancelled','failed'))
       or exists (select from public.subscription_payment_pauses where subscriber_id = p_subscriber_id
                  and status in ('active','resume_pending'))
       or exists (select from public.paystack_checkout_sessions where customer_email = lower(owner_email)
                  and status = 'pending' and expires_at > now())
       or exists (select from public.subscription_recurring_charge_attempts a join public.subscriptions s using (subscription_id)
                  where s.subscriber_id = p_subscriber_id and a.status = 'pending')
       or exists (select from public.paystack_card_update_jobs j where j.status <> 'completed'
                  and (j.subscription_id in (p_duplicate_id,p_canonical_id)
                       or lower(j.payload #>> '{data,customer,email}') = lower(owner_email)
                       or (j.subscription_id is null and j.status in ('pending','processing'))))
       or exists (select from public.subscription_events e where e.provider = 'paystack'
                  and (e.subscription_id in (p_duplicate_id,p_canonical_id)
                       or e.provider_payment_id in (p_charge_reference,p_agreement_code)
                       or lower(e.payload #>> '{data,customer,email}') = lower(owner_email))
                  and (e.event_type = 'paystack.duplicate_retired' or e.processing_status = 'processing'
                       or (e.received_at >= debt.first_failed_at and
                           (e.event_type = 'charge.success'
                            or lower(e.event_status) in ('pending','unknown','success','successful','paid','processing','ongoing','queued')
                            or e.payload #>> '{data,paid}' in ('true','1')
                            or (e.event_type in ('paystack.authorization_retry','paystack.card_update_retry','paystack.card_update_refund_retry')
                                and (e.event_status is distinct from 'failed' or e.provider_transaction_id is not null
                                     or e.payload->>'retry_reference' is not null or e.payload->>'reference' is not null
                                     or e.payload #>> '{data,reference}' is not null))))))
    then
        raise exception 'Another agreement, payment, recovery or billing operation requires review';
    end if;

    update public.subscriptions set status = 'cancelled', cancelled_at = now()
     where subscription_id = p_duplicate_id and updated_at = p_duplicate_updated_at and status = 'active';
    if not found then raise exception 'The reviewed duplicate has changed'; end if;
    insert into public.subscription_events(subscription_id, provider, provider_payment_id, event_type,
        event_status, processing_status, event_dedupe_key, payload)
    values (p_duplicate_id, 'paystack', p_charge_reference, 'paystack.duplicate_retired', 'confirmed',
        'processed', 'paystack.duplicate_retired/' || p_duplicate_id,
        jsonb_build_object('canonical_subscription_id',p_canonical_id, 'canonical_subscription_code',p_agreement_code,
                           'charge_event_id',p_charge_event_id, 'recovery_id',p_recovery_id))
    returning event_id into strict marker_id;
    return marker_id;
end;
$$;
