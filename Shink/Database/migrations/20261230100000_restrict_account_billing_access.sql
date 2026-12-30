-- Existing web and mobile endpoints use service_role for these tables.
-- Leave the publishable-key catalogue, checkout API and live sessions intact.
begin;
set local lock_timeout = '3s';

-- Sessions and raw provider events are internal, including for their owner.
drop policy if exists auth_sessions_select_own on public.auth_sessions;
drop policy if exists auth_sessions_update_own on public.auth_sessions;
drop policy if exists subscription_events_select_own on public.subscription_events;

-- Remove broad default grants, including inherited PUBLIC access. Keep the
-- existing service_role privileges and RLS on all of these tables.
revoke all privileges on table
    public.auth_sessions, public.admin_users, public.subscriber_admin_audit,
    public.subscription_events, public.payment_webhook_failures,
    public.abandoned_cart_recoveries, public.paystack_checkout_sessions,
    public.paystack_card_update_jobs, public.store_customer_details,
    public.subscription_payment_pauses, public.subscription_payment_recoveries,
    public.subscription_plan_changes, public.subscription_recurring_charge_attempts,
    public.subscription_cancellation_feedback, public.subscription_discount_codes,
    public.subscription_discount_code_redemptions, public.subscription_discount_code_tiers,
    public.subscribers, public.subscriber_notifications, public.subscriptions, public.store_orders
from public, anon, authenticated;

-- Allow only user-facing fields on the existing owner-scoped policies.
-- New columns, including provider identifiers and admin fields, stay private.
grant select (subscriber_id, email, first_name, last_name, display_name, mobile_number,
              profile_image_url, created_at, updated_at),
      update (first_name, last_name, display_name, mobile_number)
    on public.subscribers to authenticated;

grant select (notification_id, subscriber_id, notification_type, title, body,
              image_path, image_alt, href, created_at, read_at, cleared_at),
      update (read_at, cleared_at)
    on public.subscriber_notifications to authenticated;

grant select (subscription_id, subscriber_id, tier_code, status, subscribed_at,
              next_renewal_at, cancelled_at, billing_amount_zar, billing_period_months)
    on public.subscriptions to authenticated;

grant select (order_id, order_reference, product_slug, product_name, quantity,
              unit_price_zar, total_price_zar, currency, payment_status, created_at, paid_at, shipped_at)
    on public.store_orders to authenticated;

-- Abort atomically if this installation lacks the expected permission boundary.
do $$
declare
    target regclass;
begin
    foreach target in array array['public.auth_sessions'::regclass, 'public.subscribers'::regclass,
        'public.subscriber_notifications'::regclass, 'public.subscriptions'::regclass,
        'public.subscription_events'::regclass, 'public.store_orders'::regclass] loop
        if not (select relrowsecurity from pg_class where oid = target)
           or not has_table_privilege('service_role', target, 'select')
           or not has_table_privilege('service_role', target, 'insert')
           or not has_table_privilege('service_role', target, 'update')
           or not has_table_privilege('service_role', target, 'delete')
           or has_any_column_privilege('anon', target, 'select,insert,update')
           or has_table_privilege('authenticated', target, 'select,insert,update,delete') then
            raise exception 'Unexpected access configuration on %', target;
        end if;
    end loop;
end;
$$;
commit;
