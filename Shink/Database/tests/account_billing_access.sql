-- Run once in a fresh, disposable local database with:
-- psql -X -d shink_account_access_regression -f Shink/Database/tests/account_billing_access.sql
\set ON_ERROR_STOP on
do $$
begin
    if current_database() <> 'shink_account_access_regression' or inet_server_addr() is not null
       or to_regclass('public.subscribers') is not null then
        raise exception 'Use an empty local shink_account_access_regression database over a Unix socket';
    end if;
    if not exists (select from pg_roles where rolname = 'anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname = 'authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname = 'service_role') then create role service_role bypassrls; end if;
end;
$$;

create schema auth;
create function auth.jwt() returns jsonb language sql stable as $$
    select current_setting('request.jwt.claims', true)::jsonb
$$;
grant usage on schema auth to authenticated;
\ir ../migrations/20260312_subscription_ledger.sql
\ir ../migrations/20260315_subscriber_profile_fields.sql
\ir ../migrations/20260321_auth_sessions.sql
\ir ../migrations/20260413_subscriber_notifications.sql
\ir ../migrations/20260413_subscriber_notification_clear_state.sql
\ir ../migrations/20260413_subscriber_notification_rls_policies.sql
create table public.story_views (subscriber_id uuid);
create table public.story_listen_events (subscriber_id uuid);
create table public.story_favorites (subscriber_id uuid);
create table public.story_favourites (subscriber_id uuid);
\ir ../migrations/20260413_remaining_rls_policies.sql
\ir ../migrations/20260416_store_orders.sql
\ir ../migrations/20260429_self_service_subscription_cancellation.sql
\ir ../migrations/20261109201138_store_order_shipping.sql
alter table public.subscribers add column profile_image_url text, add column disabled_at timestamptz,
    add column disabled_reason text, add column disabled_by_admin_email text;
alter table public.subscriptions add column billing_amount_zar numeric, add column billing_period_months integer;

-- Only grants are relevant for these internal tables.
create table public.admin_users (id int);
create table public.subscriber_admin_audit (id int);
create table public.payment_webhook_failures (id int);
create table public.abandoned_cart_recoveries (id int);
create table public.paystack_checkout_sessions (id int);
create table public.paystack_card_update_jobs (id int);
create table public.store_customer_details (id int);
create table public.subscription_payment_pauses (id int);
create table public.subscription_payment_recoveries (id int);
create table public.subscription_plan_changes (id int);
create table public.subscription_recurring_charge_attempts (id int);
create table public.subscription_cancellation_feedback (id int);
create table public.subscription_discount_codes (id int);
create table public.subscription_discount_code_redemptions (id int);
create table public.subscription_discount_code_tiers (id int);

grant all on all tables in schema public to anon, authenticated, service_role;
grant select (provider_token) on public.subscriptions to public;
grant update (disabled_at) on public.subscribers to authenticated;
insert into public.subscribers(email) values ('member@example.test'), ('other@example.test');
insert into public.auth_sessions(session_id, email, expires_at)
    values (gen_random_uuid(), 'member@example.test', now() + interval '1 day');
insert into public.subscriptions(subscriber_id, tier_code, provider_payment_id, status, subscribed_at, provider_token)
    select subscriber_id, 'all_stories_monthly', subscriber_id::text, 'active', now(), 'synthetic' from public.subscribers;
insert into public.subscriber_notifications(subscriber_id, notification_type, source_key, title)
    select subscriber_id, 'test', 'fixture', 'Example' from public.subscribers;
insert into public.store_orders(order_reference, product_slug, product_name, quantity, unit_price_zar, total_price_zar,
    customer_name, customer_email, customer_phone, delivery_address_line_1, delivery_city, delivery_postal_code)
    select subscriber_id::text, 'product', 'Example', 1, 12, 12, 'Example', email, '000', 'Street', 'City', '0000'
    from public.subscribers;

\ir ../migrations/20261230100000_restrict_account_billing_access.sql
\ir ../migrations/20261230100000_restrict_account_billing_access.sql

begin;
set local role anon;
do $$
begin
    assert (select count(*) from public.subscription_tiers) = 3;
    assert not has_column_privilege(current_user, 'public.subscriptions', 'provider_token', 'select');
end;
$$;

set local role authenticated;
set local request.jwt.claims = '{"email":"member@example.test"}';
do $$
declare
    affected integer;
    statement text;
begin
    -- Real owner policies continue to isolate records, including nested subscriber checks.
    assert (select array_agg(email) from public.subscribers) = array['member@example.test'];
    assert (select count(subscription_id) from public.subscriptions where status = 'active') = 1;
    assert (select count(order_id) from public.store_orders) = 1;
    update public.subscribers set display_name = 'Updated';
    get diagnostics affected = row_count;
    assert affected = 1;
    update public.subscriber_notifications set read_at = now(), cleared_at = now();
    get diagnostics affected = row_count;
    assert affected = 1;
    foreach statement in array array[
        'select session_id from public.auth_sessions',
        'update public.auth_sessions set revoked_at = null',
        'update public.auth_sessions set expires_at = now()',
        'select disabled_by_admin_email from public.subscribers',
        'update public.subscribers set disabled_at = null',
        'update public.subscribers set disabled_reason = null',
        'update public.subscriber_notifications set title = ''Changed''',
        'select provider_token from public.subscriptions',
        'select provider_email_token from public.subscriptions',
        'select provider_payment_id from public.subscriptions',
        'select payload from public.subscription_events',
        'select raw_verify_response from public.store_orders',
        'select raw_webhook_payload from public.store_orders',
        'select * from public.paystack_checkout_sessions',
        'select * from public.store_customer_details'
    ] loop
        begin
            execute statement;
            raise exception 'Unexpected permission for %', statement;
        exception when insufficient_privilege then null;
        end;
    end loop;
end;
$$;

set local role service_role;
do $$
begin
    assert (select count(*) from public.auth_sessions where expires_at > now() and revoked_at is null) = 1;
    assert (select count(*) from public.subscriptions where provider_token = 'synthetic') = 2;
    update public.auth_sessions set revoked_at = now();
    update public.subscribers set disabled_at = now() where email = 'member@example.test';
    insert into public.subscription_events(subscription_id, event_type, payload)
        select subscription_id, 'fixture', '{}' from public.subscriptions;
    assert (select count(payload) from public.subscription_events) = 2;
    assert (select count(*) from public.subscribers where email = 'other@example.test' and display_name is null) = 1;
end;
$$;
rollback;
