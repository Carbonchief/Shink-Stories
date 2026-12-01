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
create table public.auth_sessions (session_id integer primary key, email text, created_at timestamptz, user_agent text);

\ir ../migrations/20261201110000_admin_new_subscribers.sql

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
rollback;
