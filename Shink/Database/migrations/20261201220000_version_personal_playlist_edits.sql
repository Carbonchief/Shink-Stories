-- The revision describes the editable title and ordered items, including removals
-- caused by catalog changes. Existing playlists acquire it on their next read.
create function public.get_subscriber_playlists_versioned(p_email text, p_playlist_id uuid default null)
returns table (playlist_id uuid, title text, story_slugs text[], revision text)
language sql stable security invoker set search_path = pg_catalog
as $$
    select p.playlist_id, p.title, p.story_slugs,
           md5(jsonb_build_array(p.title, p.story_slugs)::text)
    from public.get_subscriber_playlists(p_email, p_playlist_id) with ordinality
        as p(playlist_id, title, story_slugs, ordinal)
    order by p.ordinal;
$$;

create function public.save_subscriber_playlist_versioned(p_email text, p_playlist_id uuid,
    p_title text, p_story_slugs text[], p_expected_revision text)
returns table (playlist_id uuid, title text, story_slugs text[], revision text)
language plpgsql security invoker set search_path = pg_catalog
as $$
declare
    owner_id uuid;
    saved_id uuid;
    current_revision text;
    normalized_email text := lower(btrim(coalesce(p_email, '')));
    normalized_title text := btrim(coalesce(p_title, ''));
    slugs text[] := coalesce(p_story_slugs, '{}'::text[]);
begin
    if normalized_email = '' or position('@' in normalized_email) <= 1 then
        raise exception 'Invalid account' using errcode = '22023';
    end if;
    if char_length(normalized_title) not between 1 and 80 or cardinality(slugs) > 100 then
        raise exception 'Invalid playlist name or size' using errcode = '22023';
    end if;
    if exists (select 1 from unnest(slugs) slug
        where slug is null or btrim(slug) = '' or slug <> lower(btrim(slug)))
       or (select count(distinct slug) from unnest(slugs) slug) <> cardinality(slugs) then
        raise exception 'Invalid or duplicate story' using errcode = '22023';
    end if;
    if exists (select 1 from unnest(slugs) as requested(story_slug) where not exists (
        select 1 from public.stories s where s.slug = requested.story_slug and s.status = 'published'
        and s.deleted_at is null and coalesce(s.story_type, 'story') <> 'video')) then
        raise exception 'Story unavailable' using errcode = '22023';
    end if;

    insert into public.subscribers (email) values (normalized_email) on conflict (email) do nothing;
    -- Serialize saves for one account so concurrent creates cannot exceed its limit.
    select s.subscriber_id into owner_id from public.subscribers s
        where s.email = normalized_email for update;

    if p_playlist_id is null then
        if (select count(*) from public.subscriber_playlists p where p.subscriber_id = owner_id) >= 5 then
            raise exception 'Playlist limit reached' using errcode = '22023';
        end if;
        insert into public.subscriber_playlists (subscriber_id, title) values (owner_id, normalized_title)
            returning subscriber_playlists.playlist_id into saved_id;
    else
        select p.playlist_id into saved_id from public.subscriber_playlists p
            where p.playlist_id = p_playlist_id and p.subscriber_id = owner_id for update;
        if not found then
            raise exception 'Playlist unavailable' using errcode = 'PT404';
        end if;
        select p.revision into current_revision
            from public.get_subscriber_playlists_versioned(normalized_email, saved_id) p;
        if p_expected_revision is null or current_revision is distinct from p_expected_revision then
            raise exception 'Playlist changed' using errcode = 'PT409';
        end if;
        update public.subscriber_playlists p set title = normalized_title where p.playlist_id = saved_id;
    end if;

    -- Replace title and ordered items in one transaction; failures preserve the old list.
    delete from public.subscriber_playlist_items i where i.playlist_id = saved_id;
    insert into public.subscriber_playlist_items (playlist_id, story_slug, sort_order)
        select saved_id, slug, (position - 1)::integer from unnest(slugs) with ordinality as items(slug, position);
    return query select p.* from public.get_subscriber_playlists_versioned(normalized_email, saved_id) p;
end;
$$;

-- Older servers can still create lists, but cannot perform a blind replacement.
create or replace function public.save_subscriber_playlist(p_email text, p_playlist_id uuid, p_title text, p_story_slugs text[])
returns table (playlist_id uuid, title text, story_slugs text[])
language sql security invoker set search_path = pg_catalog
as $$
    select p.playlist_id, p.title, p.story_slugs
    from public.save_subscriber_playlist_versioned(p_email, p_playlist_id, p_title, p_story_slugs, null) p;
$$;

revoke all on function public.get_subscriber_playlists_versioned(text, uuid),
    public.save_subscriber_playlist_versioned(text, uuid, text, text[], text) from public, anon, authenticated;
grant execute on function public.get_subscriber_playlists_versioned(text, uuid),
    public.save_subscriber_playlist_versioned(text, uuid, text, text[], text) to service_role;
