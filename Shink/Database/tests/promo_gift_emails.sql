-- Empty disposable PostgreSQL database over a local Unix socket only.
-- psql -X -d shink_promo_gift_regression -f Shink/Database/tests/promo_gift_emails.sql
\set ON_ERROR_STOP on
do $$
begin
    if current_database() <> 'shink_promo_gift_regression' or inet_server_addr() is not null
       or to_regclass('public.subscribers') is not null then
        raise exception 'Use an empty local shink_promo_gift_regression database';
    end if;
    if not exists (select from pg_roles where rolname = 'anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname = 'authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname = 'service_role') then create role service_role bypassrls; end if;
end;
$$;

\ir ../migrations/20260312_subscription_ledger.sql
\ir ../migrations/20260313_multi_provider_payments.sql
\ir ../migrations/20260414_resource_types.sql
\ir ../migrations/20260414_resource_documents.sql
\ir ../migrations/20260421_wordpress_user_pmpro_migration.sql
\ir ../migrations/20260428_admin_subscriber_management.sql
\ir ../migrations/20260430_subscription_code_settings.sql
\ir ../migrations/20260522_paystack_percentage_discount_codes.sql
-- Unrelated analytics functions referenced in the free redemption RPC migration.
create function public.get_admin_analytics_snapshot() returns int language sql as 'select 1';
create function public.get_admin_analytics_snapshot_base() returns int language sql as 'select 1';
\ir ../migrations/20260528_security_hardening.sql
grant select, insert, update, delete on all tables in schema public to service_role;
\ir ../migrations/20261230110000_promo_gift_emails.sql

begin;
set local plpgsql.check_asserts = on;
set local role service_role;
do $$
declare
    member uuid;
    other_member uuid;
    category uuid;
    doc uuid;
    free_code uuid;
    paid_code uuid;
    gift record;
    first_lease uuid;
    job uuid;
    result jsonb;
    role_name text;
begin
    assert (select relrowsecurity from pg_class where oid = 'public.promo_gift_emails'::regclass);
    foreach role_name in array array['anon','authenticated'] loop
        assert not has_table_privilege(role_name, 'public.promo_gift_emails', 'select,insert,update,delete');
        assert not has_function_privilege(role_name,'public.claim_promo_gift_emails(integer)','execute');
        assert not has_function_privilege(role_name,'public.complete_promo_gift_email(uuid,uuid,text)','execute');
        assert not has_function_privilege(role_name,'public.fail_promo_gift_email(uuid,uuid,boolean,text)','execute');
    end loop;

    insert into public.subscription_tiers(tier_code, display_name, billing_period_months, price_zar, payfast_plan_slug)
        values ('gratis','Gratis',1,0,'gratis');
    insert into public.subscribers(email) values ('one@example.test') returning subscriber_id into member;
    insert into public.subscribers(email) values ('two@example.test') returning subscriber_id into other_member;
    insert into public.resource_types(slug, name) values ('gift','Gift') returning resource_type_id into category;
    insert into public.resource_documents(resource_type_id, slug, title, file_name, storage_bucket, storage_object_key)
        values (category,'test','Original','test.pdf','test','test.pdf') returning resource_document_id into doc;
    insert into public.subscription_discount_codes(code) values ('FREE') returning discount_code_id into free_code;
    insert into public.subscription_discount_code_tiers(discount_code_id, tier_code)
        values (free_code,'gratis'), (free_code,'all_stories_monthly');
    insert into public.subscription_discount_codes(code, discount_kind, discount_percent, bypass_payment, gift_resource_document_id)
        values ('PAID','percentage',25,false,doc) returning discount_code_id into paid_code;

    -- No retroactive send for old, unconfigured, disabled or imported awards.
    result := public.redeem_signup_discount_code('one@example.test','FREE','gratis');
    assert (result->>'success')::boolean;
    update public.subscription_discount_codes set gift_resource_document_id = doc where discount_code_id = free_code;
    update public.resource_documents set is_enabled = false where resource_document_id = doc;
    result := public.redeem_signup_discount_code('one@example.test','FREE','gratis');
    assert (result->>'success')::boolean;
    update public.resource_documents set is_enabled = true where resource_document_id = doc;
    update public.resource_types set is_enabled = false where resource_type_id = category;
    result := public.redeem_signup_discount_code('one@example.test','FREE','gratis');
    assert (result->>'success')::boolean;
    update public.resource_types set is_enabled = true where resource_type_id = category;
    insert into public.subscription_discount_code_redemptions(discount_code_id, subscriber_id, email, redeemed_at, source_system, bypassed_payment)
        values (free_code, member,'legacy@example.test',now(),'wordpress_pmpro',true),
               (paid_code, member,'billing@example.test',now(),'shink_app',false);
    assert not exists (select from public.promo_gift_emails);

    -- The real free RPC supports both gratis (no subscription row) and paid-tier bypass.
    result := public.redeem_signup_discount_code('one@example.test','FREE','gratis');
    assert (result->>'success')::boolean and result->>'subscription_id' is null;
    assert (select count(*) from public.promo_gift_emails) = 1;
    result := public.redeem_signup_discount_code('one@example.test','FREE','all_stories_monthly');
    assert (result->>'success')::boolean and result->>'subscription_id' is not null;
    assert (select count(*) from public.promo_gift_emails) = 1, 'duplicate gift';

    -- Recheck the actual subscriber and resource, even if the code has since been edited.
    update public.subscription_discount_codes set gift_resource_document_id = null where discount_code_id = free_code;
    update public.resource_documents set title = 'Edited', is_enabled = false where resource_document_id = doc;
    assert not exists (select from public.claim_promo_gift_emails(1));
    update public.resource_documents set is_enabled = true where resource_document_id = doc;
    update public.resource_types set is_enabled = false where resource_type_id = category;
    assert not exists (select from public.claim_promo_gift_emails(1));
    update public.resource_types set is_enabled = true where resource_type_id = category;
    update public.subscribers set disabled_at = now() where subscriber_id = member;
    assert not exists (select from public.claim_promo_gift_emails(1));
    update public.subscribers set disabled_at = null where subscriber_id = member;
    assert not exists (select from public.claim_promo_gift_emails(0));

    select * into strict gift from public.claim_promo_gift_emails(1);
    assert gift.recipient_email = 'one@example.test' and gift.gift_title = 'Original' and gift.resource_document_id = doc;
    job := gift.gift_id;
    first_lease := gift.lease_id;
    assert not exists (select from public.claim_promo_gift_emails(1)), 'concurrent claim';
    assert not public.fail_promo_gift_email(job,gen_random_uuid(),true,'resend_transport');
    update public.promo_gift_emails set available_at = now() where gift_id = job;
    assert not public.complete_promo_gift_email(job,first_lease,'expired');
    select * into strict gift from public.claim_promo_gift_emails(1);
    assert gift.gift_id = job and gift.lease_id <> first_lease;
    assert not public.fail_promo_gift_email(job,first_lease,false,'invalid_gift');
    assert not public.complete_promo_gift_email(job,gift.lease_id,E' \n\t');
    assert public.complete_promo_gift_email(job,gift.lease_id,'receipt');
    assert not public.complete_promo_gift_email(job,gift.lease_id,'duplicate');
    assert not exists (select from public.claim_promo_gift_emails(1));

    -- Only confirmed new discounted Paystack activations count. The same subscriber
    -- can earn a separate gift from a second code.
    insert into public.subscriptions(subscriber_id, tier_code, provider, provider_payment_id, status, subscribed_at,
        recurring_billing_mode, discount_code_id, discount_percent, discount_duration, discount_payments_used,
        undiscounted_billing_amount_zar, authorization_reusable, provider_token, source_system)
    select member, 'all_stories_monthly','paystack', label, state, now(), 'paystack_authorization_schedule',
        paid_code, 25,'lifetime', used,79,true,'test-' || label, origin
    from (values ('pending','pending',1,'shink_app'), ('renewal','active',2,'shink_app'),
                 ('legacy','active',1,'wordpress_pmpro'), ('failed','failed',1,'shink_app')) t(label,state,used,origin);
    update public.subscriptions set status = 'active' where provider_payment_id = 'failed';
    assert (select count(*) from public.promo_gift_emails) = 1;
    update public.subscriptions set status = 'active' where provider_payment_id = 'pending';
    update public.subscriptions set status = 'active', discount_code_id = paid_code where provider_payment_id = 'pending';
    update public.subscriptions set discount_payments_used = 2 where provider_payment_id = 'pending';
    assert (select count(*) from public.promo_gift_emails) = 2;

    -- Backoff, error redaction and the six-attempt ceiling.
    for attempt in 1..6 loop
        select * into strict gift from public.claim_promo_gift_emails(1);
        assert gift.recipient_email = 'one@example.test' and gift.gift_title = 'Edited';
        assert public.fail_promo_gift_email(gift.gift_id,gift.lease_id,true,'one@example.test');
        assert not exists (select from public.claim_promo_gift_emails(1));
        assert exists (select from public.promo_gift_emails where gift_id = gift.gift_id
            and last_error_code = 'delivery_failed' and attempt_count = attempt
            and ((attempt < 6 and available_at = now() + interval '5 minutes' * (1 << (attempt - 1)))
              or (attempt = 6 and failed_at is not null and available_at is null)));
        if attempt < 6 then
            update public.promo_gift_emails set available_at = now() where gift_id = gift.gift_id;
        end if;
    end loop;

    insert into public.subscriptions(subscriber_id, tier_code, provider, provider_payment_id, status, subscribed_at,
        recurring_billing_mode, discount_code_id, discount_percent, discount_duration, discount_payments_used,
        undiscounted_billing_amount_zar, authorization_reusable, provider_token)
    values (other_member,'all_stories_monthly','paystack','direct','active',now(),'paystack_authorization_schedule',
        paid_code,25,'lifetime',1,79,true,'test-direct');
    select * into strict gift from public.claim_promo_gift_emails(1);
    assert gift.recipient_email = 'two@example.test';
    update public.promo_gift_emails set first_attempt_at = now() - interval '23 hours', available_at = now()
        where gift_id = gift.gift_id;
    assert not exists (select from public.claim_promo_gift_emails(1)), 'idempotency window expired';
    assert exists (select from public.promo_gift_emails where gift_id = gift.gift_id
        and last_error_code = 'retry_window_expired' and failed_at is not null and available_at is null);

    update public.subscription_discount_codes set gift_resource_document_id = doc where discount_code_id = free_code;
    result := public.redeem_signup_discount_code('two@example.test','FREE','all_stories_monthly');
    assert (result->>'success')::boolean;
    select * into strict gift from public.claim_promo_gift_emails(1);
    assert public.fail_promo_gift_email(gift.gift_id,gift.lease_id,false,'resend_http_422');
    assert exists (select from public.promo_gift_emails where gift_id = gift.gift_id
        and last_error_code = 'resend_http_422' and failed_at is not null and available_at is null);

    -- Simulate a worker crash on the last attempt and changes before sending.
    insert into public.subscribers(email) values ('expired@example.test'), ('before@example.test'), ('missing@example.test');
    perform public.redeem_signup_discount_code('expired@example.test','FREE','gratis');
    select * into strict gift from public.claim_promo_gift_emails(1);
    update public.promo_gift_emails set attempt_count = 6, available_at = now() where gift_id = gift.gift_id;
    perform public.redeem_signup_discount_code('before@example.test','FREE','gratis');
    update public.subscribers set email = 'after@example.test' where email = 'before@example.test';
    assert not exists (select from public.claim_promo_gift_emails(1));
    assert exists (select from public.promo_gift_emails where gift_id = gift.gift_id and last_error_code = 'attempt_limit'
        and failed_at is not null and available_at is null and lease_id is null);
    assert exists (select from public.promo_gift_emails where recipient_email = 'before@example.test'
        and last_error_code = 'recipient_changed' and failed_at is not null and available_at is null);
    perform public.redeem_signup_discount_code('missing@example.test','FREE','gratis');
    delete from public.resource_documents where resource_document_id = doc;
    assert not exists (select from public.claim_promo_gift_emails(1));
    assert exists (select from public.promo_gift_emails where recipient_email = 'missing@example.test'
        and last_error_code = 'document_deleted' and failed_at is not null and available_at is null);
    assert not exists (select from public.subscription_discount_codes where gift_resource_document_id is not null);
    delete from public.subscribers where subscriber_id not in (member,other_member);
    update public.subscribers set email = 'deleted+test@example.invalid', disabled_by_admin_email = 'self_service_deletion',
        disabled_at = now() where subscriber_id = member;
    assert not exists (select from public.promo_gift_emails where subscriber_id = member);
    assert (select count(*) from public.promo_gift_emails) = 2;
    delete from public.subscriptions where subscriber_id = other_member;
    delete from public.subscribers where subscriber_id = other_member;
    assert not exists (select from public.promo_gift_emails);
end;
$$;
rollback;
