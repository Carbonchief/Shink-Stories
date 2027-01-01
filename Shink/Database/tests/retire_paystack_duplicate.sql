-- psql -X -d shink_paystack_duplicate_regression -f Shink/Database/tests/retire_paystack_duplicate.sql
\set ON_ERROR_STOP on
do $$
begin
    if current_database() <> 'shink_paystack_duplicate_regression' or inet_server_addr() is not null
       or to_regclass('public.subscribers') is not null then
        raise exception 'Use an empty disposable local shink_paystack_duplicate_regression database';
    end if;
    if not exists (select from pg_roles where rolname='anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname='authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname='service_role') then create role service_role bypassrls; end if;
end $$;

\ir ../migrations/20260312_subscription_ledger.sql
\ir ../migrations/20260313_multi_provider_payments.sql
\ir ../migrations/20260421_wordpress_user_pmpro_migration.sql
\ir ../migrations/20260424_subscription_payment_recovery_resend.sql
\ir ../migrations/20260428_admin_subscriber_management.sql
\ir ../migrations/20260428_paystack_authorization_retry_recovery.sql
\ir ../migrations/20260429_self_service_subscription_cancellation.sql
\ir ../migrations/20260430_paystack_checkout_sessions.sql
\ir ../migrations/20260430_subscription_code_settings.sql
\ir ../migrations/20260501_payfast_recurring_amount_and_failure_logging.sql
\ir ../migrations/20260522_paystack_percentage_discount_codes.sql
\ir ../migrations/20260529_paystack_event_idempotency_and_plan_changes.sql
\ir ../migrations/20260529_paystack_subscription_token_uniqueness.sql
\ir ../migrations/20260629_subscription_payment_pauses.sql
\ir ../migrations/20261031174228_paystack_card_update_jobs.sql
\ir ../migrations/20261127101028_customer_payment_recovery.sql
\ir ../migrations/20261220193000_paystack_renewal_reference_conflict.sql
\ir ../migrations/20261230101000_paystack_receipt_fingerprints.sql

begin isolation level serializable;
set local plpgsql.check_asserts = on;
grant select, insert, update on all tables in schema public to service_role;
set local role service_role;
\ir ../maintenance/retire_paystack_duplicate.sql

do $$
declare
    scenario text;
    member uuid;
    email text;
    code text;
    ref text;
    tx text;
    card text;
    original public.subscriptions;
    canonical public.subscriptions;
    debt public.subscription_payment_recoveries;
    receipt public.subscription_events;
    marker bigint;
    rejected boolean;
begin
    foreach scenario in array array[
        'legacy','fingerprint','disabled','another member','other active','wrong agreement','wrong reference',
        'wrong transaction','wrong tier','wrong price','other card','unexpired','archived','stale version',
        'receipt card','receipt amount','receipt id','missing action','ambiguous receipt','prior marker',
        'submitted','paid','pending payment','pending checkout','pending card','pending recurring','expired grace',
        'legacy retry','paid invoice','marker conflict'
    ] loop
        member := gen_random_uuid();
        email := member::text || '@example.test';
        code := 'SUB_' || replace(member::text, '-', '');
        ref := (case when scenario = 'archived' then 'archived-' else 'charge-' end) || member;
        tx := (1000 + (select count(*) from public.subscriptions))::text;
        card := 'synthetic-' || member;
        insert into public.subscribers(subscriber_id,email,disabled_at)
        values (member,email,case when scenario='disabled' then now() end);
        insert into public.subscriptions(subscriber_id,tier_code,provider_payment_id,provider_token,
            status,subscribed_at,next_renewal_at,billing_amount_zar)
        values (member,'all_stories_monthly',code,card,'active',now()-interval '1 year',
            now()+interval '2 days',case when scenario='wrong price' then 79 else 55 end)
        returning * into canonical;

        insert into public.subscriptions(subscriber_id,tier_code,provider_payment_id,provider_transaction_id,
            provider_token,status,subscribed_at,next_renewal_at,billing_amount_zar)
        values (member,case when scenario='wrong tier' then 'all_stories_yearly' else 'story_corner_monthly' end,
            ref,tx,case when scenario='other card' then 'different' else card end,'active',now()-interval '40 days',
            case when scenario='unexpired' then now()+interval '1 day' else now()-interval '10 days' end,55)
        returning * into original;

        insert into public.subscription_payment_recoveries(subscription_id,provider,provider_payment_id,first_failed_at,
            grace_ends_at,authorization_retry_status,authorization_retry_reference,authorization_retry_error,
            authorization_retry_due_at,authorization_retry_attempted_at)
        values (canonical.subscription_id,'paystack',code,now()-interval '2 days',
            case when scenario='expired grace' then now()-interval '1 day' else now()+interval '2 days' end,
            'failed',case when scenario='submitted' then 'unresolved' end,
            'Paystack charge authorization is nog nie volledig opgestel nie.',now()-interval '1 day',now()-interval '1 day')
        returning * into debt;
        insert into public.subscription_events(subscription_id,provider_payment_id,provider_transaction_id,event_type,
            event_status,event_dedupe_key,received_at,payload)
        values (original.subscription_id,ref,tx,'charge.success','success',ref,original.subscribed_at,
            jsonb_build_object('data',jsonb_build_object(
                'id',case when scenario='receipt id' then 1 else tx::bigint end,
                'reference',ref,'currency','ZAR','amount',case when scenario='receipt amount' then 7900 else 5500 end,
                'customer',jsonb_build_object('email',email),
                'metadata',case when scenario<>'missing action' then jsonb_build_object('invoice_action','create') end,
                'authorization',jsonb_build_object('authorization_code',case scenario
                    when 'receipt card' then 'different'
                    when 'fingerprint' then 'sha256:' || encode(sha256(convert_to(card,'UTF8')), 'hex')
                    else card end))))
        returning * into receipt;
        -- The old worker reused this subscription's provider_payment_id for earlier
        -- charges. Their own references and transaction IDs are different.
        insert into public.subscription_events(subscription_id,provider_payment_id,provider_transaction_id,event_type,event_status,
            event_dedupe_key,received_at,payload)
        values (original.subscription_id,ref,'9' || tx,'charge.success','success','earlier-' || ref,
                now()-interval '70 days',jsonb_build_object('data',jsonb_build_object('id',('9' || tx)::bigint,
                    'reference','earlier-' || ref)));
        insert into public.subscription_events(subscription_id,provider_payment_id,event_type,event_status,
            event_dedupe_key,received_at,payload)
        values (canonical.subscription_id,code,'paystack.authorization_retry','failed','attempt-' || ref,
                debt.authorization_retry_attempted_at,case when scenario='legacy retry' then '{"retry_reference":"prior"}'::jsonb
                else jsonb_build_object('retry_error',debt.authorization_retry_error) end);
        if scenario = 'other active' then
            insert into public.subscriptions(subscriber_id,tier_code,provider_payment_id,status,subscribed_at)
            values (member,'all_stories_yearly','SUB_other','active',now());
        elsif scenario in ('ambiguous receipt','prior marker','paid','pending payment','paid invoice') then
            insert into public.subscription_events(subscription_id,provider_payment_id,event_type,event_status,
                event_dedupe_key,received_at,payload)
            values (original.subscription_id,ref,case scenario
                when 'prior marker' then 'paystack.duplicate_retired'
                when 'pending payment' then 'paystack.authorization_retry'
                when 'paid' then 'invoice.update' when 'paid invoice' then 'invoice.create' else 'charge.success' end,
                case scenario when 'pending payment' then 'unknown' when 'paid invoice' then 'paid' else 'success' end,'other-' || ref,
                case when scenario in ('ambiguous receipt','prior marker') then original.subscribed_at else now() end,
                jsonb_build_object('data',jsonb_build_object('reference',ref)));
        elsif scenario = 'marker conflict' then
            -- An insert failure must roll back cancellation too.
            insert into public.subscription_events(event_type,event_dedupe_key,payload)
            values ('unrelated','paystack.duplicate_retired/' || original.subscription_id,'{}');
        elsif scenario = 'pending checkout' then
            insert into public.paystack_checkout_sessions(checkout_kind,customer_email,tier_code,plan_slug,amount_in_cents,
                callback_url,reference,authorization_url,expires_at)
            values ('subscription',email,'all_stories_monthly','test',5500,'test',ref,'test',now()+interval '1 hour');
        elsif scenario = 'pending card' then
            insert into public.paystack_card_update_jobs(subscription_id,job_key,payload)
            values (canonical.subscription_id,ref,'{}');
        elsif scenario = 'pending recurring' then
            insert into public.subscription_recurring_charge_attempts(subscription_id,reference,due_at,amount_zar)
            values (canonical.subscription_id,ref,now(),55);
        end if;

        rejected := false;
        begin
            marker := pg_temp.retire_paystack_duplicate(
                case when scenario='another member' then gen_random_uuid() else member end,
                original.subscription_id,case when scenario='wrong reference' then 'other' else ref end,
                case when scenario='wrong transaction' then '1' else tx end,
                canonical.subscription_id,case when scenario='wrong agreement' then 'SUB_other' else code end,
                debt.recovery_id,receipt.event_id,original.updated_at,canonical.updated_at,
                case when scenario='stale version' then debt.updated_at-interval '1 second' else debt.updated_at end);
        exception
            when no_data_found or too_many_rows or raise_exception then
                assert scenario <> 'marker conflict';
                rejected := true;
            when unique_violation then
                assert scenario = 'marker conflict';
                rejected := true;
        end;
        assert rejected = (scenario not in ('legacy','fingerprint')), scenario;
        assert (select s = canonical from public.subscriptions s where subscription_id=canonical.subscription_id);
        assert (select r = debt from public.subscription_payment_recoveries r where recovery_id=debt.recovery_id);
        assert (select e = receipt from public.subscription_events e where event_id=receipt.event_id);
        assert (select count(*) = 1 from public.subscription_events
                where subscription_id=original.subscription_id and provider_payment_id=ref
                  and provider_transaction_id='9' || tx and payload #>> '{data,reference}'='earlier-' || ref);
        if rejected then
            assert (select s = original from public.subscriptions s where subscription_id=original.subscription_id);
        else
            assert (select s.status='cancelled' and s.cancelled_at=now() and
                to_jsonb(s)-'{status,cancelled_at,updated_at}'::text[] =
                to_jsonb(original)-'{status,cancelled_at,updated_at}'::text[]
                from public.subscriptions s where subscription_id=original.subscription_id);
            assert (select subscription_id=original.subscription_id and provider_payment_id=ref
                and provider='paystack' and event_type='paystack.duplicate_retired'
                and processing_status='processed' and event_status='confirmed'
                and payload->>'canonical_subscription_id'=canonical.subscription_id::text
                and payload->>'canonical_subscription_code'=code and payload::text not like '%' || card || '%'
                from public.subscription_events where event_id=marker);
            begin
                perform pg_temp.retire_paystack_duplicate(member,original.subscription_id,ref,tx,
                    canonical.subscription_id,code,debt.recovery_id,receipt.event_id,
                    original.updated_at,canonical.updated_at,debt.updated_at);
                assert false, 'A repeated retirement should be refused';
            exception when no_data_found then null;
            end;
            -- Exercise the real reservation function against the repaired fixture.
            -- No provider is contacted. Only the original agreement may reserve once.
            assert exists (select from public.reserve_customer_payment_recovery(
                debt.recovery_id,'failed',null,'customer-retry-' || repeat('a',32),
                55,email,code,now()+interval '28 days'));
            assert not exists (select from public.reserve_customer_payment_recovery(
                debt.recovery_id,'failed',null,'customer-retry-' || repeat('b',32),
                55,email,code,now()+interval '28 days'));
        end if;
    end loop;
    assert (select count(*) from public.subscription_events where event_type='paystack.duplicate_retired'
            and event_status='confirmed') = 2;
end $$;
rollback;
