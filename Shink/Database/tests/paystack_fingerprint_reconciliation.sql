-- Run once in an empty, disposable database over a local Unix socket:
-- psql -X -d shink_paystack_receipts_regression -f Shink/Database/tests/paystack_fingerprint_reconciliation.sql
\set ON_ERROR_STOP on
do $$
begin
    if current_database() <> 'shink_paystack_receipts_regression' or inet_server_addr() is not null
       or to_regclass('public.subscribers') is not null then
        raise exception 'Use an empty local shink_paystack_receipts_regression database';
    end if;
    if not exists (select from pg_roles where rolname = 'anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname = 'authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname = 'service_role') then create role service_role bypassrls; end if;
end;
$$;

\ir ../migrations/20260312_subscription_ledger.sql
\ir ../migrations/20260313_multi_provider_payments.sql
\ir ../migrations/20260429_self_service_subscription_cancellation.sql
alter table public.subscriptions
    add column source_system text default 'shink_app',
    add column discount_code_id uuid,
    add column billing_amount_zar numeric(10,2) default 79,
    add column recurring_billing_mode text default 'provider_subscription',
    add column authorization_reusable boolean default true;
\ir ../migrations/20260529_paystack_event_idempotency_and_plan_changes.sql
\ir ../migrations/20260529_paystack_subscription_token_uniqueness.sql
\ir ../migrations/20261220193000_paystack_renewal_reference_conflict.sql
\ir ../migrations/20261230101000_paystack_receipt_fingerprints.sql

begin;
grant select, insert, update on all tables in schema public to service_role;
set local role service_role;
do $$
declare
    token text := 'synthetic-authorization';
    fingerprint text := 'sha256:' || encode(sha256(convert_to(token, 'UTF8')), 'hex');
    different text := 'sha256:' || encode(sha256(convert_to('other', 'UTF8')), 'hex');
    renewal timestamptz := now() + interval '30 days';
    scenario record;
    member uuid;
    canonical uuid;
    duplicate uuid;
    agreement text;
    charge text;
    renewal_ref text;
    invoice jsonb;
    failed_index text;
begin
    -- Each run has one interrupted subscription, the active charge-reference
    -- duplicate, its charge and failed invoice, and a new paid renewal invoice.
    for scenario in select * from (values
        ('legacy',         token,       token,       token,       true),
        ('mixed',          token,       token,       fingerprint, true),
        ('mixed-retry',    fingerprint, token,       fingerprint, true),
        ('new',            fingerprint, fingerprint, fingerprint, true),
        ('other-charge',   different,   fingerprint, fingerprint, false),
        ('other-invoice',  fingerprint, different,   fingerprint, false),
        ('other-renewal',  fingerprint, fingerprint, different,   false),
        ('other-reference',fingerprint, fingerprint, fingerprint, false)
    ) as t(label, charge_code, invoice_code, renewal_code, should_merge) loop
        agreement := 'SUB_' || scenario.label;
        charge := 'charge-' || scenario.label;
        renewal_ref := 'renewal-' || scenario.label;
        insert into public.subscribers(email) values (scenario.label || '@example.test')
            returning subscriber_id into member;
        insert into public.subscriptions(subscriber_id,tier_code,provider_payment_id,provider_token,status,subscribed_at)
            values (member,'all_stories_monthly',agreement,token,'failed',now() - interval '60 days')
            returning subscription_id into canonical;
        insert into public.subscriptions(subscriber_id,tier_code,provider_payment_id,provider_token,status,
                                         subscribed_at,next_renewal_at)
            values (member,'all_stories_monthly',charge,token,'active',now() - interval '30 days',now())
            returning subscription_id into duplicate;

        invoice := jsonb_build_object('domain','test','amount',7900,'paid',true,
            'customer',jsonb_build_object('email',scenario.label || '@example.test'),
            'subscription',jsonb_build_object('subscription_code',agreement,'next_payment_date',renewal));
        insert into public.subscription_events(subscription_id,provider_payment_id,provider_transaction_id,
            event_type,event_status,event_dedupe_key,processing_status,processing_error,payload)
        values
            (duplicate,charge,null,'charge.success','success',charge,'processed',null,
             jsonb_build_object('data',jsonb_build_object('domain','test','amount',7900,'currency','ZAR',
                'customer',invoice->'customer','reference',charge,'metadata',jsonb_build_object('invoice_action','create'),
                'authorization',jsonb_build_object('authorization_code',scenario.charge_code)))),
            (null,agreement,charge,'invoice.create','success','failed-' || charge,'failed',
             'Could not upsert Paystack subscription record.',
             jsonb_build_object('data',invoice || jsonb_build_object(
                'authorization',jsonb_build_object('authorization_code',scenario.invoice_code),
                'transaction',jsonb_build_object('status','success','currency','ZAR','reference',
                    case when scenario.label = 'other-reference' then 'unrelated' else charge end)))),
            (null,agreement,renewal_ref,'invoice.update','success',renewal_ref,'processing',null,
             jsonb_build_object('data',invoice || jsonb_build_object(
                'authorization',jsonb_build_object('authorization_code',scenario.renewal_code),
                'transaction',jsonb_build_object('status','success','currency','ZAR','reference',renewal_ref))));

        begin
            update public.subscriptions set status = 'active', next_renewal_at = renewal,
                provider_transaction_id = renewal_ref where subscription_id = canonical;
            if not scenario.should_merge then raise exception '% unexpectedly merged', scenario.label; end if;
        exception when unique_violation then
            get stacked diagnostics failed_index = constraint_name;
            if scenario.should_merge or failed_index <> 'uq_subscriptions_active_paystack_token_tier' then
                raise exception '% unexpected conflict on %', scenario.label, failed_index;
            end if;
        end;

        if scenario.should_merge then
            assert exists (select from public.subscriptions where subscription_id = canonical
                and status = 'active' and next_renewal_at = renewal and provider_token = token), scenario.label;
            assert exists (select from public.subscriptions where subscription_id = duplicate
                and status = 'cancelled' and cancelled_at is not null and provider_token is null), scenario.label;
            assert (select count(*) from public.subscription_events where subscription_id = canonical
                and provider_payment_id = agreement and processing_status = 'processed'
                and processing_error is null) = 2, scenario.label;
        else
            assert exists (select from public.subscriptions where subscription_id = canonical and status = 'failed'), scenario.label;
            assert exists (select from public.subscriptions where subscription_id = duplicate
                and status = 'active' and provider_token = token), scenario.label;
            assert exists (select from public.subscription_events where provider_payment_id = agreement
                and processing_status = 'failed' and subscription_id is null), scenario.label;
        end if;
    end loop;
end;
$$;
rollback;
