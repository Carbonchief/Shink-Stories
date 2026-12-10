create or replace function public.save_story_playlist_items(
    p_playlist_id uuid,
    p_story_ids uuid[],
    p_showcase_id uuid default null
) returns void
language plpgsql
security invoker
set search_path = ''
as $$
declare
    playlist_slug text;
begin
    select slug into strict playlist_slug
    from public.story_playlists
    where playlist_id = p_playlist_id and playlist_type = 'manual'
    for update;

    if p_story_ids is null or array_position(p_story_ids, null) is not null then
        raise exception 'Expected an array of story IDs';
    end if;

    if playlist_slug = 'gratis-stories' then
        update public.stories as s
        set access_level = 'subscriber'
        from public.story_playlist_items as i
        where i.playlist_id = p_playlist_id and i.story_id = s.story_id
          and not (s.story_id = any(p_story_ids))
          and s.access_level <> 'subscriber';

        update public.stories
        set access_level = 'free'
        where story_id = any(p_story_ids) and access_level <> 'free';
    end if;

    delete from public.story_playlist_items where playlist_id = p_playlist_id;

    insert into public.story_playlist_items (playlist_id, story_id, sort_order, is_showcase)
    select p_playlist_id, item.id, item.position, item.id is not distinct from p_showcase_id
    from unnest(p_story_ids) with ordinality as item(id, position);
end;
$$;

revoke all on function public.save_story_playlist_items(uuid, uuid[], uuid) from public, anon, authenticated;
grant execute on function public.save_story_playlist_items(uuid, uuid[], uuid) to service_role;
