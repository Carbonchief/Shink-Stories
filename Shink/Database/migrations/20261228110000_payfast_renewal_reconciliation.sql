-- A failed ITN is only a lookup hint. Only the backend that has independently
-- verified the transaction and the current agreement with Payfast may apply it.
begin;

create or replace view public.payfast_renewal_candidates
with (security_invoker = true) as
select f.failure_id, f.received_at, s.subscription_id, s.provider_payment_id,
       f.provider_transaction_id, s.provider_token, s.billing_amount_zar, s.next_renewal_at
from public.payment_webhook_failures f
join public.subscriptions s on s.provider = 'payfast' and s.provider_payment_id = f.provider_payment_id
join public.subscribers a on a.subscriber_id = s.subscriber_id
where f.provider = 'payfast' and f.event_type = 'payfast_itn' and f.event_status = 'COMPLETE'
  and f.failure_stage = 'signature-validation'
  and f.received_at between now() - interval '31 days' and now()
  and f.received_at between s.next_renewal_at - interval '3 days' and s.next_renewal_at + interval '14 days'
  and a.disabled_at is null and s.status = 'active' and s.cancelled_at is null
  and s.billing_period_months = 1 and s.billing_amount_zar > 0
  and s.tier_code in ('all_stories_monthly','story_corner_monthly')
  and s.provider_token = f.payload->>'token'
  and s.provider_payment_id = f.payload->>'m_payment_id'
  and f.provider_transaction_id = f.payload->>'pf_payment_id'
  and f.payload->>'amount_gross' = s.billing_amount_zar::text
  and case when f.provider_transaction_id ~ '^[0-9]{1,18}$' and s.provider_transaction_id ~ '^[0-9]{1,18}$'
           then f.provider_transaction_id::bigint > s.provider_transaction_id::bigint else false end
  -- Let the existing dunning workflow own subscriptions with pending recovery actions.
  and not exists (
      select 1 from public.subscription_payment_recoveries r
      where r.subscription_id = s.subscription_id and r.resolved_at is null
  )
  and not exists (
      select 1 from public.subscription_events e where e.provider = 'payfast'
      and e.provider_transaction_id = f.provider_transaction_id
  );

revoke all on public.payfast_renewal_candidates from public, anon, authenticated;
grant select on public.payfast_renewal_candidates to service_role;

create or replace function public.apply_verified_payfast_renewal(
    p_failure_id uuid, p_subscription_id uuid, p_payment_id text, p_transaction_id text,
    p_token text, p_amount numeric, p_run_date date
) returns boolean language plpgsql security invoker set search_path = '' as $$
declare
    candidate public.payfast_renewal_candidates%rowtype;
    expires_at timestamptz;
begin
    -- Recheck after the provider calls. Serialize against cancellations and other workers.
    perform 1 from public.subscriptions where subscription_id = p_subscription_id for update;
    select * into candidate from public.payfast_renewal_candidates
    where failure_id = p_failure_id and subscription_id = p_subscription_id
      and provider_payment_id = p_payment_id and provider_transaction_id = p_transaction_id
      and provider_token = p_token and billing_amount_zar = p_amount;
    if not found or p_run_date is null then return false; end if;

    -- The provider supplies a date at midnight, but runs the debit later that day.
    expires_at := ((p_run_date + 1)::timestamp at time zone 'Africa/Johannesburg') - interval '1 second';
    if expires_at <= now() or p_run_date - (candidate.next_renewal_at at time zone 'Africa/Johannesburg')::date
        not between 25 and 35 then return false; end if;

    insert into public.subscription_events
        (subscription_id, provider, provider_payment_id, provider_transaction_id, event_type,
         event_status, received_at, event_dedupe_key, processing_status, payload)
    values (p_subscription_id, 'payfast', p_payment_id, p_transaction_id, 'payfast_itn',
            'COMPLETE', candidate.received_at, 'payfast:payfast_itn:txn:' || p_transaction_id,
            'processed', jsonb_build_object('verification', 'payfast_api', 'failure_id', p_failure_id,
                'pf_payment_id', p_transaction_id, 'm_payment_id', p_payment_id,
                'payment_status', 'COMPLETE', 'amount_gross', p_amount::text, 'run_date', p_run_date))
    on conflict (provider, event_dedupe_key) do nothing;
    if not found then return false; end if;

    update public.subscriptions set next_renewal_at = expires_at,
        provider_transaction_id = p_transaction_id, updated_at = now()
    where subscription_id = p_subscription_id;
    return true;
end;
$$;
revoke all on function public.apply_verified_payfast_renewal(uuid,uuid,text,text,text,numeric,date)
    from public, anon, authenticated;
grant execute on function public.apply_verified_payfast_renewal(uuid,uuid,text,text,text,numeric,date)
    to service_role;
commit;
