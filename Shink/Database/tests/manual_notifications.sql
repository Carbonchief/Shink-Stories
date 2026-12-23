-- Run once in an empty, disposable local shink_manual_notifications_regression database.
\set ON_ERROR_STOP on
do $$
begin
    if current_database() <> 'shink_manual_notifications_regression' or inet_server_addr() is not null
        or to_regclass('public.subscribers') is not null then
        raise exception 'Use an empty local shink_manual_notifications_regression database over a Unix socket';
    end if;
    if not exists (select from pg_roles where rolname = 'anon') then create role anon; end if;
    if not exists (select from pg_roles where rolname = 'authenticated') then create role authenticated; end if;
    if not exists (select from pg_roles where rolname = 'service_role') then create role service_role bypassrls; end if;
end;
$$;
create table public.admin_users (email text primary key, is_enabled boolean not null default true);
create table public.subscribers (subscriber_id uuid primary key, email text, disabled_at timestamptz);
create table public.subscriptions (subscriber_id uuid, status text, cancelled_at timestamptz, next_renewal_at timestamptz);
create table public.stories (story_id uuid primary key, title text, slug text, status text, published_at timestamptz,
    thumbnail_image_path text, cover_image_path text, story_type text, video_object_key text, audio_object_key text,
    access_level text, summary text);
create table public.story_playlists (playlist_id uuid primary key, title text, slug text, is_enabled boolean,
    system_key text, showcase_image_path text, logo_image_path text, backdrop_image_path text);
create table public.story_playlist_items (playlist_id uuid, story_id uuid);
create table public.store_products (store_product_id uuid primary key default gen_random_uuid(), name text, slug text unique,
    is_enabled boolean default true, image_path text);
create table public.blog_posts (title text);
create table public.resource_documents (title text);

\ir ../migrations/20260413_subscriber_notifications.sql
\ir ../migrations/20260413_subscriber_notification_clear_state.sql
\ir ../migrations/20261029135259_mobile_push_notifications.sql
\ir ../migrations/20261122210000_mobile_push_artwork.sql
\ir ../migrations/20261123210000_resumable_notification_publications.sql
\ir ../migrations/20261223093000_manual_notifications.sql

begin;
grant select, insert, update on all tables in schema public to service_role;
set local role service_role;
set local timezone = 'UTC';
do $$
declare
    story uuid := gen_random_uuid();
    new_story uuid := gen_random_uuid();
    playlist uuid := gen_random_uuid();
    product uuid := gen_random_uuid();
    member uuid := gen_random_uuid();
    disabled uuid := gen_random_uuid();
    expired uuid := gen_random_uuid();
    first_send uuid := gen_random_uuid();
    second_send uuid := gen_random_uuid();
    deleted_id uuid := gen_random_uuid();
    later timestamptz := now() + interval '1 day';
begin
    assert not has_table_privilege('authenticated', 'public.manual_notifications', 'select');
    assert not has_table_privilege('authenticated', 'public.admin_manual_notifications', 'select');
    assert not has_table_privilege('anon', 'public.manual_notification_request_ids', 'select');
    assert not has_function_privilege('authenticated', 'public.edit_manual_notification(uuid,integer,text,text,timestamptz)', 'execute');
    assert not has_function_privilege('anon', 'public.delete_manual_notification(uuid,integer)', 'execute');
    assert not has_function_privilege('anon', 'public.queue_manual_notification(uuid,text,uuid,text,text,text,timestamptz)', 'execute');
    insert into public.stories(story_id, title, slug, status, audio_object_key, thumbnail_image_path)
        values (story, 'Storie', 'storie', 'published', 'storie.mp3', '~/storie.jpg');
    insert into public.story_playlists(playlist_id, title, slug, is_enabled) values (playlist, 'Reeks', 'reeks', true);
    assert not public.queue_manual_notification(gen_random_uuid(), 'playlist', playlist, 'Reeks', 'Titel', 'Leeg');
    insert into public.story_playlist_items values (playlist, story);
    assert not public.queue_manual_notification(gen_random_uuid(), 'story', story, 'Storie', 'Titel', 'Verby', now());
    assert not public.queue_manual_notification(gen_random_uuid(), 'story', story, 'Ou titel', 'Titel', 'Fout');
    assert not public.queue_manual_notification(gen_random_uuid(), 'story', story, 'Storie', '  ', 'Leeg');
    assert not public.queue_manual_notification(gen_random_uuid(), 'story', story, 'Storie', repeat('a',121), 'Te lank');
    assert public.queue_manual_notification(first_send, 'story', story, 'Storie', 'Slaaptyd!', 'Luister', later);
    assert public.queue_manual_notification(first_send, 'story', story, 'Storie', 'Slaaptyd!', 'Luister', later);
    assert not public.queue_manual_notification(first_send, 'story', story, 'Storie', 'Ander', 'Luister', later);
    assert not public.queue_manual_notification(first_send, 'story', story, 'Storie', 'Slaaptyd!', 'Ander', later);
    assert not public.edit_manual_notification(first_send, 1, '  ', 'Toets', later);
    assert not public.edit_manual_notification(first_send, 1, 'Titel', repeat('a', 201), later);
    assert not public.edit_manual_notification(first_send, 1, 'Titel', 'Toets', now());
    assert not public.edit_manual_notification(first_send, 1, 'Titel', 'Toets', null);
    assert public.edit_manual_notification(first_send, 1, 'Môre', 'Luister saam', later + interval '3 hours');
    assert not public.edit_manual_notification(first_send, 1, 'Oud', 'Oud', later);
    assert not public.delete_manual_notification(first_send, 1);
    assert exists (select from public.admin_manual_notifications where request_id = first_send and revision = 2
        and title = 'Môre' and message = 'Luister saam' and scheduled_for = later + interval '3 hours'
        and item_id = story and item_title = 'Storie' and image_path = '/storie.jpg');
    assert public.queue_manual_notification(deleted_id, 'playlist', playlist, 'Reeks', 'Titel', 'Verwyder', later);
    assert public.delete_manual_notification(deleted_id, 1);
    assert not public.delete_manual_notification(deleted_id, 1);
    assert not public.edit_manual_notification(deleted_id, 1, 'Herstel', 'Toets', later);
    assert not public.queue_manual_notification(deleted_id, 'playlist', playlist, 'Reeks', 'Titel', 'Verwyder', later);
    assert not exists (select from public.manual_notifications where request_id = deleted_id);
    insert into public.store_products(store_product_id, name, slug, image_path) values (product, 'Boek', 'boek', '~/boek.jpg');
    assert (select count(*) from public.manual_notifications) = 1;
    insert into public.store_products(name, slug, queue_publication_notification, notification_scheduled_for)
        values ('Bal', 'bal', true, later);
    assert (select count(*) from public.manual_notifications where kind = 'product' and scheduled_for = later) = 1;
    assert not exists (select from public.store_products where queue_publication_notification or notification_scheduled_for is not null);
    assert public.process_notification_publication_batch() = 0;
    assert not exists (select from public.notification_publications);

    -- A new member joins after scheduling. Only the enabled, current member receives the message.
    insert into public.subscribers(subscriber_id, disabled_at) values (member, null), (disabled, now()), (expired, null);
    insert into public.subscriptions(subscriber_id, status, next_renewal_at)
        values (member, 'active', later), (member, 'active', null), (disabled, 'active', null), (expired, 'active', now() - interval '1 day');
    insert into public.mobile_push_devices(installation_id, installation_secret_hash, subscriber_id, platform, environment, token)
        values (gen_random_uuid(), repeat('x', 64), member, 'apns', 'sandbox', repeat('x', 32));
    update public.manual_notifications set scheduled_for = now() where kind <> 'product';
    assert public.process_notification_publication_batch() = 1;
    assert not public.delete_manual_notification(first_send, 2);
    assert not public.edit_manual_notification(first_send, 2, 'Te laat', 'Toets', later);
    assert public.process_notification_publication_batch() = 0;
    assert (select count(*) from public.mobile_push_deliveries) = 1;
    assert (select href from public.subscriber_notifications where subscriber_id = member) = '/luister/storie';
    assert exists (select from public.subscriber_notifications where title = 'Môre' and body = 'Luister saam' and image_alt = 'Storie'
                   and notification_type = 'story_published' and source_key = 'manual-' || first_send);
    assert exists (select from public.claim_mobile_push_deliveries_with_artwork(array['apns'],1)
                   where title = 'Môre' and body = 'Luister saam' and href = '/luister/storie'
                   and notification_type = 'story_published' and image_path = '/storie.jpg');
    assert public.queue_manual_notification(second_send, 'story', story, 'Storie', 'Herhaal', 'Weer');
    assert public.process_notification_publication_batch() = 1;
    assert public.queue_manual_notification(second_send, 'story', story, 'Storie', 'Herhaal', 'Weer');
    assert public.process_notification_publication_batch() = 0;
    assert exists (select from public.subscriber_notifications where notification_type = 'story_published'
                   and source_key = 'manual-' || second_send and href = '/luister/storie' and title = 'Herhaal' and body = 'Weer');
    assert public.queue_manual_notification(gen_random_uuid(), 'playlist', playlist, 'Reeks', 'Vanaand se reeks', 'Luister');
    assert public.process_notification_publication_batch() = 1;
    assert exists (select from public.subscriber_notifications where href = '/luister/speellys/reeks/stories'
                   and notification_type = 'playlist_featured' and title = 'Vanaand se reeks');
    assert (select count(*) from public.mobile_push_deliveries) = 3;

    update public.store_products set is_enabled = false where slug = 'bal';
    update public.manual_notifications set scheduled_for = now() where kind = 'product';
    assert public.process_notification_publication_batch() = 0;
    assert exists (select from public.manual_notifications where kind = 'product' and state = 'skipped');
    insert into public.store_products(name, slug, queue_publication_notification, notification_title, notification_message)
        values ('Beer', 'beer', true, 'Nuus uit die winkel', 'Ontmoet Beer.');
    assert not exists (select from public.store_products where notification_title is not null or notification_message is not null);
    assert public.process_notification_publication_batch() = 1;
    assert exists (select from public.subscriber_notifications where href = '/winkel/produk/beer'
                   and notification_type = 'product_featured' and title = 'Nuus uit die winkel' and body = 'Ontmoet Beer.');
    assert (select count(*) from public.subscriber_notifications) = 4;
    assert (select count(*) from public.mobile_push_deliveries) = 3;

    -- Both immediate and scheduled promotions keep the product artwork and
    -- web link in the inbox without enqueueing push for the opted-in member.
    assert public.queue_manual_notification(gen_random_uuid(), 'product', product, 'Boek', 'Nou', 'Kyk hier');
    assert public.queue_manual_notification(gen_random_uuid(), 'product', product, 'Boek', 'Môre', 'Kyk later', later);
    assert public.process_notification_publication_batch() = 1;
    assert public.process_notification_publication_batch() = 0;
    update public.manual_notifications set scheduled_for = now() where item_id = product and state = 'pending';
    assert public.process_notification_publication_batch() = 1;
    assert (select count(*) from public.subscriber_notifications where subscriber_id = member
        and notification_type = 'product_featured' and image_path = '/boek.jpg' and href = '/winkel/produk/boek') = 2;
    assert not exists (select from public.mobile_push_deliveries d join public.subscriber_notifications n using (notification_id)
        where n.notification_type = 'product_featured');
    assert (select count(*) from public.mobile_push_deliveries) = 3;

    -- Future work must not delay automatic publication or its next batch.
    assert public.queue_manual_notification(gen_random_uuid(), 'story', story, 'Storie', 'Titel', 'Later', later);
    with additional as (
        insert into public.subscribers(subscriber_id) select gen_random_uuid() from generate_series(1, 200)
        returning subscriber_id
    )
    insert into public.subscriptions(subscriber_id, status) select subscriber_id, 'active' from additional;
    insert into public.stories(story_id, title, slug, status, audio_object_key, queue_publication_notification)
        values (new_story, 'Nuut', 'nuut', 'published', 'nuut.mp3', true);
    assert public.process_notification_publication_batch() = 200;
    assert public.process_notification_publication_batch() = 1;
    assert (select count(*) from public.subscriber_notifications where notification_type = 'story_published'
            and source_key = 'story-published-' || replace(new_story::text, '-', '')) = 201;
    -- Reusing the app's notification type must not suppress a later manual reminder.
    assert public.queue_manual_notification(gen_random_uuid(), 'story', new_story, 'Nuut', 'Weer luister?', 'Tik hier.');
    assert public.process_notification_publication_batch() = 200;
    assert public.process_notification_publication_batch() = 1;
    assert (select count(*) from public.subscriber_notifications where subscriber_id = member
            and notification_type = 'story_published' and href = '/luister/nuut') = 2;
    update public.stories set status = 'archived' where story_id = story;
    update public.manual_notifications set scheduled_for = now() where state = 'pending';
    assert public.process_notification_publication_batch() = 0;
    assert exists (select from public.manual_notifications where kind = 'story' and state = 'skipped');
end;
$$;
rollback;

-- Tests are immediate, private and independent of a scheduled broadcast.
begin;
grant select, insert, update on all tables in schema public to service_role;
set local role service_role;
do $$
declare
    me uuid := gen_random_uuid();
    other uuid := gen_random_uuid();
    story uuid := gen_random_uuid();
    scheduled uuid := gen_random_uuid();
    test uuid := gen_random_uuid();
    later timestamptz := now() + interval '2 days';
    result jsonb;
    admin_email text := 'admin@example.test';
begin
    assert not has_function_privilege('anon', 'public.send_admin_notification_test(text,uuid,text,uuid,text,text,text)', 'execute');
    assert not has_function_privilege('authenticated', 'public.send_admin_notification_test(text,uuid,text,uuid,text,text,text)', 'execute');
    insert into public.admin_users values (admin_email, true), ('missing@example.test', true);
    insert into public.subscribers (subscriber_id, email) values (me, upper(admin_email)), (other, 'other@example.test');
    insert into public.subscriptions (subscriber_id, status) values (other, 'active');
    insert into public.mobile_push_devices(installation_id, installation_secret_hash, subscriber_id, platform, environment, token, enabled)
    values (gen_random_uuid(), repeat('x',64), me, 'apns', 'sandbox', repeat('a',32), true),
           (gen_random_uuid(), repeat('x',64), me, 'fcm', 'production', repeat('b',32), true),
           (gen_random_uuid(), repeat('x',64), me, 'apns', 'sandbox', repeat('c',32), false),
           (gen_random_uuid(), repeat('x',64), other, 'apns', 'sandbox', repeat('d',32), true);
    insert into public.stories(story_id, title, slug, status, audio_object_key, thumbnail_image_path)
        values (story, 'Storie', 'storie', 'published', 'storie.mp3', '~/storie.jpg');
    assert public.queue_manual_notification(scheduled, 'story', story, 'Storie', 'Later', 'Oorspronklik', later);

    assert (public.send_admin_notification_test('other@example.test', test, 'story', story, 'Storie', 'A', 'B')->>'accountUnavailable')::boolean;
    assert (public.send_admin_notification_test('missing@example.test', test, 'story', story, 'Storie', 'A', 'B')->>'accountUnavailable')::boolean;
    update public.subscribers set disabled_at = now() where subscriber_id = me;
    assert (public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', 'A', 'B')->>'accountUnavailable')::boolean;
    update public.subscribers set disabled_at = null where subscriber_id = me;
    update public.admin_users set is_enabled = false where email = admin_email;
    assert (public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', 'A', 'B')->>'accountUnavailable')::boolean;
    update public.admin_users set is_enabled = true where email = admin_email;
    assert not (public.send_admin_notification_test(admin_email, test, 'story', null, 'Storie', 'A', 'B')->>'inboxCreated')::boolean;
    assert not (public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', ' ', 'B')->>'inboxCreated')::boolean;
    assert not (public.send_admin_notification_test(admin_email, test, 'story', story, 'Ou titel', 'A', 'B')->>'inboxCreated')::boolean;
    assert not exists (select from public.subscriber_notifications);
    assert not exists (select from public.mobile_push_deliveries);

    result := public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', ' Nuut ', ' Luister ');
    assert result = '{"inboxCreated":true,"pushDevices":2}'::jsonb;
    assert result = public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', 'Nuut', 'Luister');
    assert not (public.send_admin_notification_test(admin_email, test, 'story', story, 'Storie', 'Ander', 'Luister')->>'inboxCreated')::boolean;
    assert (select count(*) from public.subscriber_notifications) = 1;
    assert exists (select from public.subscriber_notifications where subscriber_id = me and title = 'Nuut' and body = 'Luister'
        and href = '/luister/storie' and image_path = '/storie.jpg' and notification_type = 'story_published' and (metadata->>'is_test')::boolean);
    assert (select count(*) from public.mobile_push_deliveries) = 2;
    assert (select count(*) from public.claim_mobile_push_deliveries_with_artwork(array['apns','fcm'], 10)
        where token in (repeat('a',32),repeat('b',32)) and title = 'Nuut' and body = 'Luister' and image_path = '/storie.jpg'
        and notification_type = 'story_published' and href = '/luister/storie') = 2;
    assert (select count(*) from public.manual_notifications) = 1;
    assert exists (select from public.manual_notifications where request_id = scheduled and revision = 1 and scheduled_for = later
        and title = 'Later' and message = 'Oorspronklik' and state = 'pending');
    assert not exists (select from public.notification_publications);
    assert public.process_notification_publication_batch() = 0;

    -- Test both draft and saved products with two opted-in devices.
    result := public.send_admin_notification_test(admin_email, gen_random_uuid(), 'product', null, 'Boek', 'Nuut', 'Ontdek');
    assert result = '{"inboxCreated":true,"pushDevices":0}'::jsonb;
    assert exists (select from public.subscriber_notifications where subscriber_id = me and notification_type = 'product_featured'
        and href is null and title = 'Nuut' and body = 'Ontdek');
    assert not exists (select from public.store_products);
    insert into public.store_products(name, slug, image_path) values ('Boek', 'boek', '/boek.jpg');
    result := public.send_admin_notification_test(admin_email, gen_random_uuid(), 'product',
        (select store_product_id from public.store_products where slug = 'boek'), 'Boek', 'Kyk', 'Beskikbaar');
    assert result = '{"inboxCreated":true,"pushDevices":0}'::jsonb;
    assert exists (select from public.subscriber_notifications where subscriber_id = me and notification_type = 'product_featured'
        and href = '/winkel/produk/boek' and image_path = '/boek.jpg' and title = 'Kyk' and body = 'Beskikbaar');
    assert not exists (select from public.claim_mobile_push_deliveries_with_artwork(array['apns','fcm'], 10));
    assert not exists (select from public.subscriber_notifications where subscriber_id <> me);
    assert (select count(*) from public.mobile_push_deliveries) = 2;

    update public.mobile_push_devices set enabled = false where subscriber_id = me;
    result := public.send_admin_notification_test(admin_email, gen_random_uuid(), 'story', story, 'Storie', 'Nog', 'Luister');
    assert result = '{"inboxCreated":true,"pushDevices":0}'::jsonb;

    update public.manual_notifications set scheduled_for = now() where request_id = scheduled;
    assert public.process_notification_publication_batch() = 1;
    assert exists (select from public.subscriber_notifications where subscriber_id = other and title = 'Later' and body = 'Oorspronklik');
    assert (select count(*) from public.mobile_push_deliveries) = 3;
end;
$$;
rollback;
