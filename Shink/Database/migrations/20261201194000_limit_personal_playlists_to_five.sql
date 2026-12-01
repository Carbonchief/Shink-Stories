-- Enforce the limit on creation while allowing edits to every existing playlist.
create or replace function public.save_subscriber_playlist(p_email text, p_playlist_id uuid, p_title text, p_story_slugs text[])
returns table (playlist_id uuid, title text, story_slugs text[])
language plpgsql security invoker set search_path = pg_catalog
as $$
declare
    owner_id uuid;
    saved_id uuid;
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
        update public.subscriber_playlists p set title = normalized_title
            where p.playlist_id = p_playlist_id and p.subscriber_id = owner_id
            returning p.playlist_id into saved_id;
        if saved_id is null then
            raise exception 'Playlist unavailable' using errcode = '22023';
        end if;
    end if;

    -- Replace title and ordered items in one transaction; failures preserve the old list.
    delete from public.subscriber_playlist_items i where i.playlist_id = saved_id;
    insert into public.subscriber_playlist_items (playlist_id, story_slug, sort_order)
        select saved_id, slug, (position - 1)::integer from unnest(slugs) with ordinality as items(slug, position);
    return query select saved_id, normalized_title, slugs;
end;
$$;
