begin;

-- Product announcements and private product tests stay in the inbox.
-- All other types keep the existing device eligibility and opt-in checks.
create or replace trigger enqueue_mobile_push_notification after insert on public.subscriber_notifications
    for each row when (new.notification_type <> 'product_featured')
    execute function public.enqueue_mobile_push_notification();

-- Keep future requests out of the inbox worker's ready queue. One request ID
-- identifies a single intentional send, including retries after a lost response.
create table public.manual_notifications (
    request_id uuid primary key,
    kind text not null check (kind in ('story', 'playlist', 'product')),
    item_id uuid not null,
    item_title text not null check (btrim(item_title) <> ''),
    title text not null check (length(btrim(title)) between 1 and 120),
    message text not null check (length(btrim(message)) between 1 and 200),
    created_at timestamptz not null default now(),
    scheduled_for timestamptz not null,
    revision integer not null default 1,
    state text not null default 'pending' check (state in ('pending', 'queued', 'skipped'))
);
create index manual_notifications_due on public.manual_notifications(scheduled_for, request_id)
    where state = 'pending';
alter table public.manual_notifications enable row level security;
revoke all on public.manual_notifications from public, anon, authenticated;
grant select, insert, update, delete on public.manual_notifications to service_role;

-- An acknowledged or retried creation must not recreate a deleted schedule.
-- Reserve just the ID in the same transaction as the original insert.
create table public.manual_notification_request_ids (request_id uuid primary key);
alter table public.manual_notification_request_ids enable row level security;
revoke all on public.manual_notification_request_ids from public, anon, authenticated;
grant select, insert on public.manual_notification_request_ids to service_role;

create function public.reserve_manual_notification_id()
returns trigger language plpgsql security invoker set search_path = '' as $$
begin
    insert into public.manual_notification_request_ids values (new.request_id) on conflict do nothing;
    if not found then return null; end if;
    return new;
end;
$$;
create trigger reserve_manual_notification_id before insert on public.manual_notifications
    for each row execute function public.reserve_manual_notification_id();

-- Use the story type and link understood by existing apps. The request ID
-- still distinguishes each manual send from the original publication.
create function public.manual_notification_target(p_kind text, p_item_id uuid)
returns table (title text, href text, image_path text, notification_type text)
language sql stable security invoker set search_path = '' as $$
    with published as not materialized (
        select s.* from public.stories s
        where s.status = 'published' and (s.published_at is null or s.published_at <= now())
          and nullif(btrim(case when s.story_type = 'video' then s.video_object_key else s.audio_object_key end), '') is not null
    )
    select btrim(s.title), '/luister/' || s.slug,
        coalesce(nullif(btrim(s.thumbnail_image_path), ''), nullif(btrim(s.cover_image_path), '')), 'story_published'
    from published s where p_kind = 'story' and s.story_id = p_item_id
    union all
    select btrim(p.title), '/luister/speellys/' || p.slug || '/stories',
        coalesce(nullif(btrim(p.showcase_image_path), ''), nullif(btrim(p.logo_image_path), ''), nullif(btrim(p.backdrop_image_path), '')),
        'playlist_featured'
    from public.story_playlists p
    where p_kind = 'playlist' and p.playlist_id = p_item_id and p.is_enabled
      and coalesce(p.system_key, '') not in ('speellyste', 'my-stories', 'favourites')
      and exists (select 1 from published s where p.slug = 'all-stories'
          or exists (select 1 from public.story_playlist_items i where i.playlist_id = p.playlist_id and i.story_id = s.story_id))
    union all
    select btrim(p.name), '/winkel/produk/' || p.slug, nullif(btrim(p.image_path), ''), 'product_featured'
    from public.store_products p where p_kind = 'product' and p.store_product_id = p_item_id and p.is_enabled;
$$;

-- Keep missing targets visible so admins can remove them. Resolve current
-- artwork for the editor with the same selection rules as the worker.
create view public.admin_manual_notifications with (security_invoker = true) as
    select n.*, regexp_replace(t.image_path, '^~/', '/') as image_path
    from public.manual_notifications n
    left join lateral public.manual_notification_target(n.kind, n.item_id) t
        on n.state = 'pending' and t.title = n.item_title;
revoke all on public.admin_manual_notifications from public, anon, authenticated;
grant select on public.admin_manual_notifications to service_role;

-- Tests bypass both publication queues. Where push applies, only eligible
-- devices registered to this one enabled admin account receive the test.
create function public.send_admin_notification_test(
    p_admin_email text, p_request_id uuid, p_kind text, p_item_id uuid, p_item_title text, p_title text, p_message text)
returns jsonb language plpgsql security invoker set search_path = '' as $$
declare
    recipient uuid;
    test_id uuid;
    test_key text := 'manual-test-' || p_request_id;
    test_type text;
    link text;
    artwork text;
    details jsonb := jsonb_build_object('is_test', true);
begin
    if p_request_id is null or nullif(btrim(p_item_title), '') is null
        or coalesce(length(btrim(p_title)), 0) not between 1 and 120
        or coalesce(length(btrim(p_message)), 0) not between 1 and 200 then
        return jsonb_build_object('inboxCreated', false);
    end if;

    begin
        select s.subscriber_id into strict recipient
        from public.admin_users a join public.subscribers s on lower(s.email) = a.email
        where a.email = lower(btrim(p_admin_email)) and a.is_enabled and s.disabled_at is null;
    exception when no_data_found or too_many_rows then
        return jsonb_build_object('inboxCreated', false, 'accountUnavailable', true);
    end;

    -- A new product has no public URL or uploaded artwork until it is saved.
    if p_item_id is not null then
        select t.href, regexp_replace(t.image_path, '^~/', '/'), t.notification_type into link, artwork, test_type
        from public.manual_notification_target(p_kind, p_item_id) t where t.title = btrim(p_item_title);
        if not found then return jsonb_build_object('inboxCreated', false); end if;
        details := details || jsonb_build_object(p_kind || '_id', p_item_id);
    elsif p_kind = 'product' then
        test_type := 'product_featured';
    else
        return jsonb_build_object('inboxCreated', false);
    end if;

    insert into public.subscriber_notifications
        (subscriber_id, notification_type, source_key, title, body, href, image_path, image_alt, metadata)
    values (recipient, test_type, test_key, btrim(p_title), btrim(p_message), link,
        coalesce(artwork, '/branding/schink-placeholder.png'), btrim(p_item_title), details)
    on conflict (subscriber_id, source_key) do nothing;

    -- A lost response can be retried with the same ID without a second push.
    select n.notification_id into test_id from public.subscriber_notifications n
    where n.subscriber_id = recipient and n.source_key = test_key and n.notification_type = test_type
        and n.title = btrim(p_title) and n.body = btrim(p_message) and n.metadata = details;
    return jsonb_build_object('inboxCreated', test_id is not null, 'pushDevices',
        (select count(*) from public.mobile_push_deliveries d where d.notification_id = test_id));
end;
$$;

create function public.queue_manual_notification(
    p_request_id uuid, p_kind text, p_item_id uuid, p_item_title text, p_title text, p_message text, p_scheduled_for timestamptz default null)
returns boolean language plpgsql security invoker set search_path = '' as $$
begin
    if (p_scheduled_for is null or p_scheduled_for > now())
        and length(btrim(p_title)) between 1 and 120
        and length(btrim(p_message)) between 1 and 200
        and exists (select 1 from public.manual_notification_target(p_kind, p_item_id) t where t.title = btrim(p_item_title)) then
        insert into public.manual_notifications (request_id, kind, item_id, item_title, title, message, scheduled_for)
        values (p_request_id, p_kind, p_item_id, btrim(p_item_title), btrim(p_title), btrim(p_message), coalesce(p_scheduled_for, now()));
    end if;

    return exists (select 1 from public.manual_notifications n
        where n.request_id = p_request_id and n.kind = p_kind and n.item_id = p_item_id
        and n.item_title = btrim(p_item_title) and n.title = btrim(p_title) and n.message = btrim(p_message)
        and n.scheduled_for = coalesce(p_scheduled_for, n.created_at) and n.state in ('pending', 'queued'));
end;
$$;

-- Both mutations lock the same row as dispatch. A stale dialog cannot
-- overwrite a newer edit or change a notification already in delivery.
create function public.edit_manual_notification(
    p_request_id uuid, p_revision integer, p_title text, p_message text, p_scheduled_for timestamptz)
returns boolean language plpgsql security invoker set search_path = '' as $$
begin
    update public.manual_notifications n
       set title = btrim(p_title), message = btrim(p_message), scheduled_for = p_scheduled_for,
           revision = n.revision + 1
     where n.request_id = p_request_id and n.state = 'pending' and n.revision = p_revision
       and p_scheduled_for > now() and length(btrim(p_title)) between 1 and 120
       and length(btrim(p_message)) between 1 and 200
       and exists (select 1 from public.manual_notification_target(n.kind, n.item_id) t where t.title = n.item_title);
    return found;
end;
$$;

create function public.delete_manual_notification(p_request_id uuid, p_revision integer)
returns boolean language plpgsql security invoker set search_path = '' as $$
begin
    delete from public.manual_notifications
    where request_id = p_request_id and state = 'pending' and revision = p_revision;
    return found;
end;
$$;

-- Consume these insert-only commands like the first-publication story flag.
-- The product and its optional notification commit or roll back together.
alter table public.store_products
    add column queue_publication_notification boolean not null default false,
    add column notification_title text,
    add column notification_message text,
    add column notification_scheduled_for timestamptz;
create function public.queue_new_product_notification()
returns trigger language plpgsql security invoker set search_path = '' as $$
begin
    if not new.is_enabled or new.notification_scheduled_for <= now() then
        raise exception 'Product must be enabled and any scheduled time must be in the future';
    end if;
    insert into public.manual_notifications(request_id, kind, item_id, item_title, title, message, scheduled_for)
    values (gen_random_uuid(), 'product', new.store_product_id, btrim(new.name),
        btrim(coalesce(new.notification_title, new.name)),
        btrim(coalesce(new.notification_message, 'Nou beskikbaar in die Schink-winkel.')), coalesce(new.notification_scheduled_for, now()));
    new.queue_publication_notification := false;
    new.notification_title := null;
    new.notification_message := null;
    new.notification_scheduled_for := null;
    return new;
end;
$$;
create trigger queue_new_product_notification before insert on public.store_products
    for each row when (new.queue_publication_notification) execute function public.queue_new_product_notification();

-- Preserve the existing resumable batch and its RPC contract.
alter function public.process_notification_publication_batch() rename to process_ready_notification_batch;
create function public.process_notification_publication_batch()
returns integer language plpgsql security invoker set search_path = '' as $$
declare
    request public.manual_notifications;
    target record;
    recipients uuid[];
begin
    select * into request from public.manual_notifications
        where state = 'pending' and scheduled_for <= now()
        order by scheduled_for, request_id limit 1 for update skip locked;
    if found then
        select * into target from public.manual_notification_target(request.kind, request.item_id)
            where title = request.item_title;
        if not found then
            update public.manual_notifications set state = 'skipped' where request_id = request.request_id;
        else
            -- Same audience as first publication, evaluated at dispatch, never at scheduling.
            select coalesce(array_agg(s.subscriber_id order by s.subscriber_id), '{}'::uuid[]) into recipients
            from public.subscribers s
            where s.disabled_at is null and exists (
                select 1 from public.subscriptions sub where sub.subscriber_id = s.subscriber_id
                    and sub.status = 'active'
                    and (sub.cancelled_at is null or sub.cancelled_at > now())
                    and (sub.next_renewal_at is null or sub.next_renewal_at >= now())
            );
            insert into public.notification_publications
                (source_key, notification_type, title, body, href, image_path, image_alt, metadata, audience, completed_at)
            values ('manual-' || request.request_id, target.notification_type, request.title, request.message, target.href,
                coalesce(regexp_replace(target.image_path, '^~/', '/'), '/branding/schink-placeholder.png'),
                target.title, jsonb_build_object(request.kind || '_id', request.item_id),
                recipients, case when cardinality(recipients) = 0 then now() end);
            update public.manual_notifications set state = 'queued' where request_id = request.request_id;
        end if;
    end if;
    return public.process_ready_notification_batch();
end;
$$;

revoke all on function public.manual_notification_target(text, uuid),
    public.send_admin_notification_test(text, uuid, text, uuid, text, text, text),
    public.reserve_manual_notification_id(), public.delete_manual_notification(uuid, integer),
    public.edit_manual_notification(uuid, integer, text, text, timestamptz),
    public.queue_manual_notification(uuid, text, uuid, text, text, text, timestamptz),
    public.queue_new_product_notification(), public.process_notification_publication_batch() from public, anon, authenticated;
grant execute on function public.manual_notification_target(text, uuid),
    public.send_admin_notification_test(text, uuid, text, uuid, text, text, text),
    public.reserve_manual_notification_id(), public.delete_manual_notification(uuid, integer),
    public.edit_manual_notification(uuid, integer, text, text, timestamptz),
    public.queue_manual_notification(uuid, text, uuid, text, text, text, timestamptz),
    public.queue_new_product_notification(), public.process_notification_publication_batch() to service_role;
commit;
