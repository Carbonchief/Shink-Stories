begin;
set local lock_timeout = '3s';

alter table public.subscription_discount_codes
    add column gift_resource_document_id uuid references public.resource_documents on delete set null;
create index subscription_discount_codes_gift_document_idx
    on public.subscription_discount_codes (gift_resource_document_id) where gift_resource_document_id is not null;

-- A code awards at most one gift per subscriber, even across callback retries.
-- Keep that record if a PDF is removed, without blocking the removal.
create table public.promo_gift_emails (
    gift_id uuid primary key default gen_random_uuid(),
    discount_code_id uuid not null references public.subscription_discount_codes on delete cascade,
    subscriber_id uuid not null references public.subscribers on delete cascade,
    recipient_email text not null,
    gift_title text not null,
    resource_document_id uuid references public.resource_documents on delete set null,
    created_at timestamptz not null default now(),
    first_attempt_at timestamptz,
    attempt_count integer not null default 0 check (attempt_count between 0 and 6),
    lease_id uuid,
    -- Next attempt time while idle, lease expiry while claimed, NULL when finished.
    available_at timestamptz default now(),
    last_error_code text,
    failed_at timestamptz,
    sent_at timestamptz,
    provider_id text,
    unique (discount_code_id, subscriber_id)
);
create index promo_gift_emails_due_idx on public.promo_gift_emails (available_at, gift_id)
    where available_at is not null;
create index promo_gift_emails_subscriber_idx on public.promo_gift_emails (subscriber_id);
create index promo_gift_emails_document_idx on public.promo_gift_emails (resource_document_id);
alter table public.promo_gift_emails enable row level security;
revoke all on public.promo_gift_emails from public, anon, authenticated;
grant select, insert, update, delete on public.promo_gift_emails to service_role;

-- Capture the selected PDF and subscriber address in the same transaction as
-- the award. A missing or hidden resource never invalidates a successful signup.
create function public.enqueue_promo_gift_email()
returns trigger language plpgsql security invoker set search_path = ''
as $$
begin
    -- A callback replay, an ordinary billing update or a recovery must not
    -- pick up a gift that was configured after the original payment.
    if tg_op = 'UPDATE' then
        if old.discount_code_id = new.discount_code_id and old.status <> 'pending' then
            return null;
        end if;
    end if;

    insert into public.promo_gift_emails
        (discount_code_id, subscriber_id, recipient_email, gift_title, resource_document_id)
    select c.discount_code_id, s.subscriber_id, lower(btrim(s.email)), d.title, d.resource_document_id
    from public.subscription_discount_codes c
    join public.resource_documents d on d.resource_document_id = c.gift_resource_document_id
    join public.resource_types t on t.resource_type_id = d.resource_type_id
    join public.subscribers s on s.subscriber_id = new.subscriber_id
    where c.discount_code_id = new.discount_code_id and c.discount_kind = tg_argv[0]
      and c.is_active and d.is_enabled and t.is_enabled and s.disabled_at is null
      and btrim(s.email) ~ '^[^@[:space:]]+@[^@[:space:]]+$'
    on conflict (discount_code_id, subscriber_id) do nothing;
    return null;
end;
$$;

-- Gratis redemptions have no granted_subscription_id. The paid redemption
-- ledger entry is a separate, best-effort write, so capture paid gifts from
-- the initial Paystack activation itself. Neither trigger backfills old rows.
create trigger promo_gift_free_redemption after insert on public.subscription_discount_code_redemptions
    for each row when (new.source_system = 'shink_app' and new.bypassed_payment and new.subscriber_id is not null)
    execute function public.enqueue_promo_gift_email('free_access');
create trigger promo_gift_paid_activation after insert or update of discount_code_id, status on public.subscriptions
    for each row when (new.source_system = 'shink_app' and new.provider = 'paystack'
        and new.status = 'active' and new.cancelled_at is null
        and new.recurring_billing_mode = 'paystack_authorization_schedule'
        and new.discount_code_id is not null and new.discount_payments_used = 1)
    execute function public.enqueue_promo_gift_email('percentage');

-- Self-service account deletion anonymizes subscribers in place.
create function public.erase_deleted_subscriber_gift_emails()
returns trigger language plpgsql security invoker set search_path = ''
as $$
begin
    delete from public.promo_gift_emails where subscriber_id = new.subscriber_id;
    return null;
end;
$$;
create trigger erase_deleted_subscriber_gift_emails after update of disabled_by_admin_email on public.subscribers
    for each row when (new.disabled_by_admin_email = 'self_service_deletion')
    execute function public.erase_deleted_subscriber_gift_emails();

-- Resend uses gift_id as the stable idempotency key. Start the 23-hour
-- safety window on first claim, so unsent backlog can wait for configuration.
create function public.claim_promo_gift_emails(p_limit integer)
returns table(gift_id uuid, lease_id uuid, recipient_email text, gift_title text, resource_document_id uuid)
language sql security invoker set search_path = ''
as $$
    -- Retire abandoned final leases and permanently invalid destinations.
    -- Temporarily hidden documents and disabled accounts remain on hold.
    with expired as (
        select q.gift_id, case
            when q.resource_document_id is null then 'document_deleted'
            when lower(btrim(s.email)) <> q.recipient_email then 'recipient_changed'
            when q.attempt_count >= 6 then 'attempt_limit'
            else 'retry_window_expired' end as reason
        from public.promo_gift_emails q
        join public.subscribers s on s.subscriber_id = q.subscriber_id
        where p_limit > 0 and q.available_at <= now() and (
            q.resource_document_id is null or lower(btrim(s.email)) <> q.recipient_email
            or q.attempt_count >= 6 or q.first_attempt_at <= now() - interval '23 hours')
        order by q.available_at, q.gift_id limit 100 for update of q skip locked
    )
    update public.promo_gift_emails q
       set lease_id = null, available_at = null, failed_at = now(), last_error_code = e.reason
      from expired e where q.gift_id = e.gift_id;

    with candidates as (
        select q.gift_id
        from public.promo_gift_emails q
        join public.subscribers s on s.subscriber_id = q.subscriber_id
        join public.resource_documents d on d.resource_document_id = q.resource_document_id
        join public.resource_types t on t.resource_type_id = d.resource_type_id
        where q.available_at <= now() and q.attempt_count < 6
          and (q.first_attempt_at is null or q.first_attempt_at > now() - interval '23 hours')
          and s.disabled_at is null and lower(btrim(s.email)) = q.recipient_email
          and d.is_enabled and t.is_enabled
        order by q.available_at, q.gift_id
        limit greatest(0, least(coalesce(p_limit, 0), 50))
        for update of q skip locked
    )
    update public.promo_gift_emails q
       set lease_id = gen_random_uuid(), available_at = now() + interval '5 minutes',
           first_attempt_at = coalesce(q.first_attempt_at, now()), attempt_count = q.attempt_count + 1
      from candidates c where q.gift_id = c.gift_id
    returning q.gift_id, q.lease_id, q.recipient_email, q.gift_title, q.resource_document_id;
$$;

create function public.complete_promo_gift_email(p_gift_id uuid, p_lease_id uuid, p_provider_id text)
returns boolean language sql security invoker set search_path = ''
as $$
    with finished as (
        update public.promo_gift_emails
           set sent_at = now(), provider_id = btrim(p_provider_id), last_error_code = null,
               available_at = null, lease_id = null
         where gift_id = p_gift_id and lease_id = p_lease_id and available_at > now()
           and p_provider_id ~ '[^[:space:]]'
        returning 1
    )
    select exists (select from finished);
$$;

create function public.fail_promo_gift_email(p_gift_id uuid, p_lease_id uuid, p_retryable boolean, p_error_code text)
returns boolean language sql security invoker set search_path = ''
as $$
    with owned as (
        select gift_id, first_attempt_at, now() + interval '5 minutes' * (1 << (attempt_count - 1)) as retry_at,
               attempt_count
        from public.promo_gift_emails
        where gift_id = p_gift_id and lease_id = p_lease_id and available_at > now()
        for update
    ), decision as (
        select gift_id, case when p_retryable and attempt_count < 6
            and retry_at < first_attempt_at + interval '23 hours' then retry_at end as next_attempt
        from owned
    ), finished as (
        update public.promo_gift_emails q
           set lease_id = null, available_at = d.next_attempt,
               failed_at = case when d.next_attempt is null then now() end,
               last_error_code = case
                   when p_error_code in ('invalid_gift','resend_transport','resend_invalid_response')
                     or p_error_code ~ '^resend_http_[1-5][0-9]{2}$' then p_error_code
                   else 'delivery_failed' end
          from decision d where d.gift_id = q.gift_id
        returning 1
    )
    select exists (select from finished);
$$;

revoke all on function public.enqueue_promo_gift_email(), public.erase_deleted_subscriber_gift_emails(),
    public.claim_promo_gift_emails(integer), public.complete_promo_gift_email(uuid,uuid,text),
    public.fail_promo_gift_email(uuid,uuid,boolean,text) from public, anon, authenticated;
grant execute on function public.claim_promo_gift_emails(integer), public.complete_promo_gift_email(uuid,uuid,text),
    public.fail_promo_gift_email(uuid,uuid,boolean,text) to service_role;
commit;
