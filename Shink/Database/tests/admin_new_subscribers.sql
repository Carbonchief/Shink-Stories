-- Run with psql -X -d shink_new_subscribers_regression -f Shink/Database/tests/admin_new_subscribers.sql
\set ON_ERROR_STOP on
begin;
set local timezone = 'UTC';
do $$
begin
    if current_database() <> 'shink_new_subscribers_regression' or inet_server_addr() is not null then
        raise exception 'Use a disposable local shink_new_subscribers_regression database over a Unix socket';
    end if;
    if not exists (select from pg_roles where rolname = 'anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname = 'authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname = 'service_role') then create role service_role; end if;
end;
$$;

create schema auth;
create schema private;
create table auth.users (email text, created_at timestamptz, is_anonymous boolean, deleted_at timestamptz);
create table private.wordpress_users (normalized_email text, user_registered timestamptz);
create table private.wordpress_membership_periods (normalized_email text, tier_code text, initial_payment numeric,
    billing_amount numeric, code_id bigint, startdate timestamptz);
create table public.subscribers (subscriber_id integer primary key, email text, created_at timestamptz);
create table public.subscriptions (subscriber_id integer, subscribed_at timestamptz, tier_code text, provider text, source_system text, status text);
alter table public.subscriptions add column created_at timestamptz, add column provider_payment_id text;
create table public.subscription_events (provider text, event_type text, event_status text, payload jsonb);
create table public.paystack_checkout_sessions (customer_email text, provider text default 'paystack',
    checkout_kind text default 'subscription', amount_in_cents integer default 100, tier_code text default 'paid',
    metadata jsonb default '{"is_subscription":true}', reference text, currency text default 'ZAR',
    status text, created_at timestamptz, updated_at timestamptz);
create table public.subscription_discount_code_redemptions (email text, redeemed_at timestamptz,
    bypassed_payment boolean, granted_subscription_id integer, tier_code text);
create table private.wordpress_membership_orders (normalized_email text, order_timestamp timestamptz,
    status text, gateway_environment text, tier_code text, gateway text, total text);
create table public.auth_sessions (session_id integer primary key, email text, created_at timestamptz, user_agent text);

\ir ../migrations/20261201110000_admin_new_subscribers.sql
\ir ../migrations/20261202120000_reconcile_new_subscriber_plans.sql

insert into auth.users values
    ('website@example.test', '2026-10-31 22:00Z', false, null),
    ('ios@example.test', '2026-11-30 21:59:59Z', false, null),
    ('older@example.test', '2026-11-01 12:00Z', false, null),
    ('excluded@example.test', '2026-11-30 22:00Z', false, null),
    ('anonymous@example.test', '2026-11-01 12:00Z', true, null),
    ('deleted@example.test', '2026-11-01 12:00Z', false, '2026-11-02');
insert into private.wordpress_users values (' Older@Example.Test ', '2026-04-15'), ('late@example.test','2026-11-12');
insert into private.wordpress_membership_periods values ('late@example.test','all_stories_monthly',0,59,null,'2026-11-12');
insert into public.subscribers values
    (1,' Website@Example.Test ', '2026-11-02'),
    (2,'ios@example.test', '2026-11-30 21:59:59Z'),
    (3,'android@example.test', '2026-11-03 08:00Z'),
    (4,'norecord@example.test', '2026-11-10 10:00Z');
insert into public.subscriptions values
    (1, '2026-11-01 10:00Z', 'gratis', 'free', 'website', 'active'),
    (1, '2026-11-01 22:00Z', 'paid', 'paystack', 'website', 'active'),
    (2, '2026-11-30 21:59:59Z', 'gratis', 'free', 'app', 'active'),
    (2, '2026-11-30 21:59:59Z', 'paid', 'apple', 'app', 'cancelled'),
    (3, '2026-11-03 08:01Z', 'paid', 'free', 'school_seat', 'active'),
    (4, '2026-11-10 10:00Z', 'paid', 'paystack', 'website', 'pending'),
    (4, '2026-11-10 10:01Z', 'paid', 'payfast', 'website', 'failed');
insert into public.auth_sessions values
    (1, 'Website@Example.Test', '2026-10-31 21:59:59.5Z', 'Mozilla/5.0'),
    (2, 'website@example.test', '2026-10-31 22:00:02Z', 'Dalvik/2.1.0'),
    (3, 'ios@example.test', '2026-11-30 22:00:05Z', 'Shink.Mobile/33'),
    (4, 'android@example.test', '2026-11-03 08:01Z', 'Dalvik/2.1.0'),
    (5, 'late@example.test', '2026-11-12 00:01:01Z', 'Mozilla/5.0');

do $$
begin
    if has_function_privilege('anon', 'public.admin_new_subscribers(date,date)', 'execute')
       or has_function_privilege('authenticated', 'public.admin_new_subscribers(date,date)', 'execute') then
        raise exception 'The signup list must only be accessible to the admin service';
    end if;
end;
$$;

-- The cases below use a separate signup month so the existing cohort expectations stay independent.
insert into public.subscribers values
    (10,'reprovisioned@example.test','2020-09-12 08:00Z'),
    (11,'future-paid@example.test','2020-09-12 08:00Z'),
    (12,'import@example.test','2020-09-12 08:00Z'),
    (13,'charge@example.test','2020-09-12 08:00Z'),
    (14,'checkout@example.test','2020-09-12 08:00Z'),
    (15,'code@example.test','2020-09-12 08:00Z'),
    (16,'legacy@example.test','2020-09-12 08:00Z'),
    (17,'overnight@example.test','2020-09-12 08:00Z');
insert into auth.users values ('login@example.test','2020-09-12 10:00Z',false,null);
insert into public.subscriptions values
    (10,'2020-09-18','gratis','paystack','shink_app','active','2020-09-12','gratis-10'),
    (10,'2020-09-12 22:00Z','paid','paystack','shink_app','active','2020-09-12 22:00Z','paid-10'),
    (11,'2020-09-15','paid','paystack','shink_app','active','2020-09-12','paid-11'),
    (12,'2020-09-16','gratis','paystack','wordpress_pmpro','active','2020-09-12','gratis-12');
insert into public.paystack_checkout_sessions(customer_email, reference, status, created_at, updated_at) values
    ('reprovisioned@example.test','pending','pending','2020-09-12','2020-09-12'),
    ('charge@example.test','settled','pending','2020-09-12','2020-09-15'),
    ('checkout@example.test','closed','paid','2020-09-12','2020-09-12'),
    ('overnight@example.test','late','paid','2020-09-12 21:58Z','2020-09-13'),
    ('login@example.test','cancelled','cancelled','2020-09-12','2020-09-12'),
    ('login@example.test','test-payment','paid','2020-09-12','2020-09-12');
insert into public.paystack_checkout_sessions(customer_email,checkout_kind,status,created_at,updated_at)
    values ('login@example.test','store','paid','2020-09-12','2020-09-12');
insert into public.subscription_events values
    ('paystack','charge.success','success','{"data":{"domain":"live","currency":"ZAR","reference":"settled","amount":100,"paid_at":"2020-09-12T21:59:59Z"}}'),
    ('paystack','charge.success','success','{"data":{"domain":"live","currency":"ZAR","reference":"late","amount":100,"paid_at":"2020-09-12T22:00:00Z"}}'),
    ('paystack','charge.success','success','{"data":{"domain":"test","currency":"ZAR","reference":"test-payment","amount":100,"paid_at":"2020-09-12T10:00:00Z"}}');
insert into public.subscription_discount_code_redemptions values
    ('code@example.test','2020-09-12',true,1,'paid'), ('login@example.test','2020-09-12',false,null,'paid');
insert into private.wordpress_membership_orders values
    ('legacy@example.test','2020-09-12','success','live','paid','payfast','99.00'),
    ('login@example.test','2020-09-12','error','live','paid','payfast','99.00');
set local role service_role;
do $$
declare
    report jsonb := public.admin_new_subscribers('2026-11-01','2026-11-30')->'accounts';
begin
    if jsonb_array_length(report) <> 5 or exists (
        select * from (values
            ('website@example.test','2026-11-01','website','free'),
            ('ios@example.test','2026-11-30','app','paid'),
            ('android@example.test','2026-11-03','app','complimentary'),
            ('norecord@example.test','2026-11-10','unknown','unknown'),
            ('late@example.test','2026-11-12','unknown','paid')
        ) as expected
        except select email, day, source, plan from jsonb_to_recordset(report) as r(email text, day text, source text, plan text)
    ) then raise exception 'Incorrect signup breakdown: %', report; end if;
    if jsonb_array_length(public.admin_new_subscribers('2026-11-30','2026-11-30')->'accounts') <> 1
       or public.admin_new_subscribers('2026-11-20','2026-11-23')->'accounts' <> '[]'::jsonb then
        raise exception 'Incorrect date filtering';
    end if;
end;
$$;
do $$
declare
    report jsonb := public.admin_new_subscribers('2020-09-12','2020-09-12')->'accounts';
begin
    if jsonb_array_length(report) <> 9 or exists (
        select * from (values
            ('reprovisioned@example.test','free','free_provisioning','2020-09-13',true),
            ('future-paid@example.test','unknown','no_signup_plan','2020-09-15',false),
            ('import@example.test','unknown','no_signup_plan',null,false),
            ('charge@example.test','paid','paystack_charge',null,true),
            ('checkout@example.test','paid','paid_checkout',null,true),
            ('code@example.test','complimentary','code_redemption',null,false),
            ('legacy@example.test','paid','wordpress_order',null,false),
            ('overnight@example.test','unknown','no_signup_plan','2020-09-13',true),
            ('login@example.test','unknown','no_profile',null,true)
        ) as expected
        except select email, plan, evidence, "laterPaidDay", "startedCheckout" from jsonb_to_recordset(report)
            as r(email text, plan text, evidence text, "laterPaidDay" text, "startedCheckout" boolean)
    ) then raise exception 'Incorrect reconciled evidence: %', report; end if;
end;
$$;
rollback;
