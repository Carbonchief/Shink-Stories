-- Lock the same playlist row as the My Stories editor before reading its items.
create function public.append_subscriber_playlist_story(p_email text, p_playlist_id uuid, p_story_slug text)
returns jsonb language plpgsql security invoker set search_path = pg_catalog
as $$
declare
    playlist_title text;
    next_position integer;
    item record;
begin
    select p.title into playlist_title from public.subscriber_playlists p
    join public.subscribers s on s.subscriber_id = p.subscriber_id
    where s.email = lower(btrim(p_email)) and p.playlist_id = p_playlist_id
    for update of p;
    if not found then
        return jsonb_build_object('status', 'missing');
    end if;
    if not exists (select 1 from public.stories s where s.slug = p_story_slug and s.status = 'published'
        and s.deleted_at is null and coalesce(s.story_type, 'story') <> 'video') then
        return jsonb_build_object('status', 'unavailable');
    end if;
    if exists (select 1 from public.subscriber_playlist_items i
        where i.playlist_id = p_playlist_id and i.story_slug = p_story_slug) then
        return jsonb_build_object('status', 'already', 'title', playlist_title);
    end if;
    select coalesce(max(i.sort_order) + 1, 0) into next_position
    from public.subscriber_playlist_items i where i.playlist_id = p_playlist_id;
    if next_position >= 100 then
        select count(*) into next_position from public.subscriber_playlist_items i where i.playlist_id = p_playlist_id;
        if next_position >= 100 then
            return jsonb_build_object('status', 'full');
        end if;
        -- A removed catalog story can leave a gap in a previously full list.
        for item in select i.sort_order, (row_number() over (order by i.sort_order) - 1)::integer as position
            from public.subscriber_playlist_items i where i.playlist_id = p_playlist_id order by i.sort_order
        loop
            if item.sort_order <> item.position then
                update public.subscriber_playlist_items set sort_order = item.position
                where playlist_id = p_playlist_id and sort_order = item.sort_order;
            end if;
        end loop;
    end if;
    insert into public.subscriber_playlist_items (playlist_id, story_slug, sort_order)
        values (p_playlist_id, p_story_slug, next_position);
    update public.subscriber_playlists set updated_at = now() where playlist_id = p_playlist_id;
    return jsonb_build_object('status', 'added', 'title', playlist_title);
end;
$$;

revoke all on function public.append_subscriber_playlist_story(text, uuid, text) from public, anon, authenticated;
grant execute on function public.append_subscriber_playlist_story(text, uuid, text) to service_role;
