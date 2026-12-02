create or replace function public.admin_new_subscribers(p_from date, p_through date)
returns jsonb
language sql stable security definer set search_path = ''
as $$
    with identities as (
        select lower(btrim(email)) as email, created_at, false as has_profile from auth.users
        where not coalesce(is_anonymous, false) and deleted_at is null
        union all
        select lower(btrim(email)), created_at, true from public.subscribers
        union all
        select lower(btrim(normalized_email)), user_registered, false from private.wordpress_users
    ), accounts as (
        -- Take the earliest date across the full history before filtering the cohort.
        select email, bool_or(has_profile) as has_profile, min(created_at) as joined,
               (min(created_at) at time zone 'Africa/Johannesburg')::date as day
        from identities where email <> ''
        group by email
        having min(created_at) >= (p_from::timestamp at time zone 'Africa/Johannesburg')
           and min(created_at) < ((p_through + 1)::timestamp at time zone 'Africa/Johannesburg')
    ), profiles as (
        select a.email, s.subscriber_id from accounts a
        join public.subscribers s on lower(btrim(s.email)) = a.email
    ), subscription_checkouts as (
        select a.email, c.reference, c.currency, c.amount_in_cents, c.created_at, c.updated_at, c.status
        from accounts a join public.paystack_checkout_sessions c on lower(btrim(c.customer_email)) = a.email
        where c.provider = 'paystack' and c.checkout_kind = 'subscription' and c.amount_in_cents > 0
          and c.tier_code <> 'gratis' and c.metadata->>'is_subscription' = 'true'
    ), plan_history as (
        select p.email, s.subscribed_at as recorded_at,
            case when s.tier_code = 'gratis' then 1
                 when s.provider = 'free' or s.source_system in ('admin_override','discount_code','school_seat') then 2
                 when s.provider in ('paystack','payfast','apple','google_play') then 3
                 else 0 end as priority, 'subscription' as evidence
        from profiles p join public.subscriptions s using (subscriber_id)
        where s.status in ('active','cancelled')
        union all
        -- Reprovisioning updates subscribed_at on this dedicated free row. Its creation is independent evidence.
        select p.email, s.created_at, 1, 'free_provisioning'
        from profiles p join public.subscriptions s using (subscriber_id)
        where s.tier_code = 'gratis' and s.source_system = 'shink_app'
          and s.provider_payment_id = 'gratis-' || s.subscriber_id::text and s.status in ('active','cancelled')
          and (s.created_at at time zone 'Africa/Johannesburg')::date <
              (s.subscribed_at at time zone 'Africa/Johannesburg')::date
        union all
        select a.email, p.startdate,
            case when p.tier_code = 'gratis' then 1
                 when p.initial_payment > 0 or p.billing_amount > 0 then 3
                 when p.code_id is not null then 2 else 0 end, 'wordpress_membership'
        from accounts a join private.wordpress_membership_periods p on p.normalized_email = a.email
        where p.tier_code is not null
        union all
        select a.email, o.order_timestamp,
            case when o.tier_code = 'gratis' then 1 else 3 end, 'wordpress_order'
        from accounts a join private.wordpress_membership_orders o on o.normalized_email = a.email
        where o.status = 'success' and o.gateway_environment = 'live'
          and (o.tier_code = 'gratis' or (o.tier_code <> 'gratis' and o.gateway in ('payfast','paystack')
               and case when o.total ~ '^[0-9]+([.][0-9]+)?$' then o.total::numeric > 0 else false end))
        union all
        -- Match the charge to the subscription checkout. A store order or card check is not signup evidence.
        -- If the provider timestamp is missing, use a paid checkout only when both ends establish the day.
        select c.email, coalesce(charge.paid_at, case when c.status = 'paid'
                     and (c.created_at at time zone 'Africa/Johannesburg')::date =
                         (c.updated_at at time zone 'Africa/Johannesburg')::date then c.updated_at end),
               3, case when charge.paid_at is null then 'paid_checkout' else 'paystack_charge' end
        from subscription_checkouts c
        left join (
            select e.payload #>> '{data,reference}' as reference, e.payload #>> '{data,amount}' as amount,
                   e.payload #>> '{data,currency}' as currency, e.payload #>> '{data,domain}' as domain,
                   case when pg_input_is_valid(e.payload #>> '{data,paid_at}', 'timestamptz')
                         and e.payload #>> '{data,paid_at}' ~ '(Z|[+-][0-9]{2}:[0-9]{2})$'
                        then (e.payload #>> '{data,paid_at}')::timestamptz end as paid_at
            from public.subscription_events e where e.provider = 'paystack' and e.event_type = 'charge.success'
              and e.event_status = 'success'
        ) charge on charge.reference = c.reference and charge.amount = c.amount_in_cents::text and charge.currency = c.currency
        where charge.reference is null or charge.domain = 'live'
        union all
        select a.email, r.redeemed_at, 2, 'code_redemption'
        from accounts a join public.subscription_discount_code_redemptions r on lower(btrim(r.email)) = a.email
        where r.bypassed_payment and r.granted_subscription_id is not null and r.tier_code <> 'gratis'
    ), dated_plans as (
        select email, (recorded_at at time zone 'Africa/Johannesburg')::date as day, priority, evidence
        from plan_history where priority > 0 and recorded_at <= now()
    ), signup_plan as (
        -- Pick one signup-day classification even when payment, access and legacy records overlap.
        select distinct on (a.email) a.email, p.priority, p.evidence
        from accounts a join dated_plans p on p.email = a.email and p.day = a.day
        order by a.email, p.priority desc, (p.evidence = 'paystack_charge') desc,
                 (p.evidence in ('paid_checkout','wordpress_order')) desc, p.evidence
    ), signup_checkouts as (
        select distinct c.email from subscription_checkouts c join accounts a using (email)
        where (c.created_at at time zone 'Africa/Johannesburg')::date = a.day
    ), later_paid as (
        select a.email, min(p.day) as day
        from accounts a join dated_plans p on p.email = a.email and p.day > a.day and p.priority = 3
        group by a.email
    )
    select jsonb_build_object('accounts', coalesce(jsonb_agg(jsonb_build_object(
        'email', a.email, 'day', a.day,
        'source', case when session.user_agent ilike 'Shink.Mobile/%' or session.user_agent ilike 'Dalvik/%' then 'app'
                       when session.user_agent ilike 'Mozilla/%' then 'website' else 'unknown' end,
        'plan', case p.priority when 3 then 'paid' when 2 then 'complimentary' when 1 then 'free' else 'unknown' end,
        'evidence', coalesce(p.evidence, case when a.has_profile
                      then 'no_signup_plan' else 'no_profile' end),
        'startedCheckout', checkout.email is not null,
        'laterPaidDay', case when p.priority is distinct from 3 then later.day end
    ) order by a.joined desc, a.email), '[]'::jsonb))
    from accounts a left join signup_plan p using (email)
    left join later_paid later using (email)
    left join signup_checkouts checkout using (email)
    left join lateral (
        select s.user_agent from public.auth_sessions s
        where lower(btrim(s.email)) = a.email and s.created_at >= a.joined - interval '1 second'
            and s.created_at <= a.joined + interval '1 minute'
        order by s.created_at, s.session_id limit 1
    ) session on true;
$$;

revoke all on function public.admin_new_subscribers(date,date) from public, anon, authenticated;
grant execute on function public.admin_new_subscribers(date,date) to service_role;
