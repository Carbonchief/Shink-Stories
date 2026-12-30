-- Local-only synthetic fixture. See docs/private-storage-rollout.md.
\set ON_ERROR_STOP on
do $$ begin
    if current_database() <> 'shink_storage_regression' or inet_server_addr() is not null
        or to_regclass('public.subscription_events') is not null then
        raise exception 'Use a fresh disposable local shink_storage_regression database';
    end if;
    if not exists (select from pg_roles where rolname='authenticated') then create role authenticated; end if;
end $$;
create table public.subscription_events(event_id int primary key, provider text, processing_status text, payload jsonb);
create table public.payment_webhook_failures(failure_id int primary key, provider text, payload jsonb);
create table public.paystack_card_update_jobs(job_id int primary key, status text, payload jsonb);
create table public.subscription_recurring_charge_attempts(attempt_id int primary key, provider text, status text, payload jsonb);
create table public.store_orders(order_id int primary key, provider text, payment_status text, raw_verify_response jsonb, raw_webhook_payload jsonb);
create table public.auth_sessions(session_id int primary key, expires_at timestamptz, ip_address text, user_agent text);
create table public.subscriptions(provider_token text);
\ir ../migrations/20261230101000_paystack_receipt_fingerprints.sql
insert into public.subscriptions values ('AUTH_shared');
insert into public.subscription_events values
    (1,'paystack','processed','{"data":{"authorization":{"authorization_code":"AUTH_shared","last4":"sensitive"},"customer":{"email":"payer@example.invalid","phone":"sensitive"},"subscription":{"email_token":"sensitive","subscription_code":"SUB_one"},"transaction":{"reference":"tx","authorization":{"authorization_code":"AUTH_shared"}},"nested":[{"email_token":"sensitive","amount":7900}]}}'),
    (2,'paystack','processing','{"raw":"pending"}'),
    (3,'payfast','processed','{"token":"kept","phone":"kept"}');
insert into public.payment_webhook_failures values (1,'paystack','{"raw":"sensitive"}'),(2,'payfast','{"raw":"kept"}');
insert into public.paystack_card_update_jobs values (1,'completed','{"email_token":"sensitive"}'),(2,'needs_attention','{"email_token":"kept"}');
insert into public.subscription_recurring_charge_attempts values (1,'paystack','success','{"bin":"sensitive"}'),(2,'paystack','pending','{"bin":"kept"}');
insert into public.store_orders values (1,'paystack','paid','{}','{}');
insert into public.auth_sessions values (1,now()-interval '1 hour','old','old'),(2,now()+interval '1 hour','active','active');

\ir ../maintenance/minimize_historical_storage.sql
\ir ../maintenance/minimize_historical_storage.sql

do $$
declare
    receipt jsonb := (select payload->'data' from public.subscription_events where event_id=1);
    fingerprint text := 'sha256:b7aac8fb8dce14f85b7ee435802455838befae68cbb986109c794ee9c444ff1f';
begin
    assert receipt #>> '{authorization,authorization_code}' = fingerprint;
    assert receipt #>> '{transaction,authorization,authorization_code}' = fingerprint;
    assert receipt::text not like '%sensitive%' and receipt::text not like '%AUTH_shared%';
    assert receipt #>> '{nested,0,amount}' = '7900' and receipt #>> '{transaction,reference}' = 'tx';
    assert receipt #>> '{customer,email}' = 'payer@example.invalid' and receipt #>> '{subscription,subscription_code}' = 'SUB_one';
    assert (select provider_token from public.subscriptions) = 'AUTH_shared';
    assert (select payload->>'raw' from public.subscription_events where event_id=2) = 'pending';
    assert (select payload->>'phone' from public.subscription_events where event_id=3) = 'kept';
    assert (select payload from public.payment_webhook_failures where failure_id=1) = '{}';
    assert (select payload->>'raw' from public.payment_webhook_failures where failure_id=2) = 'kept';
    assert (select payload from public.paystack_card_update_jobs where job_id=1) = '{}';
    assert (select payload->>'email_token' from public.paystack_card_update_jobs where job_id=2) = 'kept';
    assert (select payload from public.subscription_recurring_charge_attempts where attempt_id=1) = '{}';
    assert (select payload->>'bin' from public.subscription_recurring_charge_attempts where attempt_id=2) = 'kept';
    assert (select payment_status='paid' and raw_verify_response is null and raw_webhook_payload is null from public.store_orders);
    assert (select ip_address is null and user_agent is null from public.auth_sessions where session_id=1);
    assert (select ip_address='active' and user_agent='active' from public.auth_sessions where session_id=2);
end;
$$;
