-- Match registration sessions without returning user agents or IP addresses to the report.
create index if not exists idx_auth_sessions_signup_email_time
    on public.auth_sessions (lower(btrim(email)), created_at, session_id);

create or replace function public.admin_new_subscribers(p_from date, p_through date)
returns jsonb
language sql stable security definer set search_path = ''
as $$
    with identities as (
        select lower(btrim(email)) as email, created_at from auth.users
        where not coalesce(is_anonymous, false) and deleted_at is null
        union all
        select lower(btrim(email)), created_at from public.subscribers
        union all
        select lower(btrim(normalized_email)), user_registered from private.wordpress_users
    ), accounts as (
        -- Take the earliest date across the full history before filtering the cohort.
        select email, min(created_at) as joined,
               (min(created_at) at time zone 'Africa/Johannesburg')::date as day
        from identities where email <> ''
        group by email
        having min(created_at) >= (p_from::timestamp at time zone 'Africa/Johannesburg')
           and min(created_at) < ((p_through + 1)::timestamp at time zone 'Africa/Johannesburg')
    ), signup_plans as (
        select a.email,
            case
                when s.tier_code = 'gratis' then 1
                when s.provider = 'free' or s.source_system in ('admin_override','discount_code','school_seat') then 2
                when s.provider in ('paystack','payfast','apple','google_play') then 3
                else 0 end as priority
        from accounts a
        join public.subscribers p on lower(btrim(p.email)) = a.email
        join public.subscriptions s on s.subscriber_id = p.subscriber_id
            and s.subscribed_at >= (a.day::timestamp at time zone 'Africa/Johannesburg')
            and s.subscribed_at < ((a.day + 1)::timestamp at time zone 'Africa/Johannesburg')
            and s.status in ('active','cancelled')
        union all
        select a.email, case
            when p.tier_code = 'gratis' then 1
            when p.initial_payment > 0 or p.billing_amount > 0 then 3
            when p.code_id is not null then 2
            else 0 end
        from accounts a join private.wordpress_membership_periods p
            on p.normalized_email = a.email and p.tier_code is not null
            and p.startdate >= (a.day::timestamp at time zone 'Africa/Johannesburg')
            and p.startdate < ((a.day + 1)::timestamp at time zone 'Africa/Johannesburg')
    ), memberships as (
        select email, max(priority) as plan_priority from signup_plans group by email
    )
    select jsonb_build_object('accounts', coalesce(jsonb_agg(jsonb_build_object(
        'email', a.email, 'day', a.day,
        'source', case when session.user_agent ilike 'Shink.Mobile/%' or session.user_agent ilike 'Dalvik/%' then 'app'
                       when session.user_agent ilike 'Mozilla/%' then 'website' else 'unknown' end,
        'plan', case m.plan_priority when 3 then 'paid' when 2 then 'complimentary' when 1 then 'free' else 'unknown' end
    ) order by a.joined desc, a.email), '[]'::jsonb))
    from accounts a left join memberships m using (email)
    left join lateral (
        select s.user_agent from public.auth_sessions s
        where lower(btrim(s.email)) = a.email and s.created_at >= a.joined - interval '1 second'
            and s.created_at <= a.joined + interval '1 minute'
        order by s.created_at, s.session_id limit 1
    ) session on true;
$$;

revoke all on function public.admin_new_subscribers(date,date) from public, anon, authenticated;
grant execute on function public.admin_new_subscribers(date,date) to service_role;
