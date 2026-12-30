-- Manual, irreversible data cleanup. Run only after the compatible server and
-- both migrations are verified, with separate approval and a recovery point.
-- One bounded batch per invocation. Repeat until each affected count is zero.
begin;
set local lock_timeout = '2s';
set local statement_timeout = '30s';

do $$
begin
    if not exists (select 1 from pg_proc
        where oid = to_regprocedure('public.reconcile_paystack_renewal_reference()')
          and prosrc like '%token_fingerprint%')
       or has_any_column_privilege('authenticated','public.subscription_events','select') then
        raise exception 'Apply and verify the permission and fingerprint migrations first';
    end if;
end;
$$;

-- For old records, keep the original accounting, recovery and support fields
-- (including manual audit events). Remove reusable credentials and card details
-- even when the provider repeated them in a nested invoice or transaction.
create or replace function pg_temp.strip_payment_details(doc jsonb)
returns jsonb language plpgsql immutable strict set search_path = '' as $$
declare
    result jsonb := '{}';
    k text;
    v jsonb;
    code text;
begin
    if jsonb_typeof(doc) = 'array' then
        return coalesce((select jsonb_agg(pg_temp.strip_payment_details(value) order by n)
            from jsonb_array_elements(doc) with ordinality as items(value, n)), '[]'::jsonb);
    end if;
    if jsonb_typeof(doc) <> 'object' then return doc; end if;
    for k, v in select key, value from jsonb_each(doc) loop
        if lower(k) in ('email_token','provider_email_token','provider_token','access_code',
                        'authorization_url','ip_address','ip','card','card_number','cvv','cvc',
                        'bin','last4','exp_month','exp_year','signature','phone','log','raw') then
            continue;
        elsif lower(k) = 'authorization' then
            if jsonb_typeof(v->'authorization_code') is distinct from 'string' then continue; end if;
            v := jsonb_build_object('authorization_code', v->'authorization_code');
        end if;
        if lower(k) = 'authorization_code' then
            if jsonb_typeof(v) <> 'string' then continue; end if;
            code := v #>> '{}';
            if code !~ '^sha256:[0-9a-f]{64}$' then
                v := to_jsonb('sha256:' || encode(sha256(convert_to(code, 'UTF8')), 'hex'));
            end if;
        elsif jsonb_typeof(v) in ('array','object') then
            v := pg_temp.strip_payment_details(v);
        end if;
        result := result || jsonb_build_object(k, v);
    end loop;
    return result;
end;
$$;

-- Never rewrite the subscriptions table, in-flight events, outstanding jobs,
-- PayFast verification evidence, or the session id, email or expiry.
with batch as (
    select event_id from public.subscription_events
    where provider = 'paystack' and processing_status = 'processed'
      and payload is distinct from pg_temp.strip_payment_details(payload)
    order by event_id limit 500 for update skip locked
)
update public.subscription_events e set payload = pg_temp.strip_payment_details(e.payload)
from batch b where e.event_id = b.event_id;

with batch as (
    select failure_id from public.payment_webhook_failures
    where provider = 'paystack' and payload is distinct from pg_temp.strip_payment_details(payload)
    order by failure_id limit 500 for update skip locked
)
update public.payment_webhook_failures f set payload = pg_temp.strip_payment_details(f.payload)
from batch b where f.failure_id = b.failure_id;

with batch as (
    select job_id from public.paystack_card_update_jobs
    where status = 'completed' and payload is distinct from pg_temp.strip_payment_details(payload)
    order by job_id limit 500 for update skip locked
)
update public.paystack_card_update_jobs j set payload = pg_temp.strip_payment_details(j.payload)
from batch b where j.job_id = b.job_id;

with batch as (
    select attempt_id from public.subscription_recurring_charge_attempts
    where provider = 'paystack' and status in ('success','failed','skipped')
      and payload is distinct from pg_temp.strip_payment_details(payload)
    order by attempt_id limit 500 for update skip locked
)
update public.subscription_recurring_charge_attempts a set payload = pg_temp.strip_payment_details(a.payload)
from batch b where a.attempt_id = b.attempt_id;

with batch as (
    select order_id from public.store_orders where provider = 'paystack'
      and (raw_verify_response is not null or raw_webhook_payload is not null)
    order by order_id limit 500 for update skip locked
)
update public.store_orders o set raw_verify_response = null, raw_webhook_payload = null
from batch b where o.order_id = b.order_id;

with batch as (
    select session_id from public.auth_sessions where expires_at < now()
      and (ip_address is not null or user_agent is not null)
    order by expires_at limit 1000 for update skip locked
)
update public.auth_sessions s set ip_address = null, user_agent = null
from batch b where s.session_id = b.session_id;

drop function pg_temp.strip_payment_details(jsonb);
commit;
