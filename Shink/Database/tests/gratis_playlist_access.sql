-- Run in a local migrated database with the Gratis playlist and at least two stories.
\set ON_ERROR_STOP on
begin;
do $$
declare
    gratis uuid;
    tracks uuid[];
    other uuid := gen_random_uuid();
begin
    select playlist_id into strict gratis from public.story_playlists where slug = 'gratis-stories';
    select array(select story_id from public.stories order by story_id limit 2) into tracks;
    if cardinality(tracks) <> 2 then raise exception 'Two stories required'; end if;
    perform public.save_story_playlist_items(gratis, '{}'::uuid[]);
    update public.stories set access_level = 'subscriber' where story_id = any(tracks);
    insert into public.story_playlists (playlist_id, slug, title, playlist_type)
    values (other, 'qa-' || other, 'Test', 'manual');
    perform public.save_story_playlist_items(other, tracks);
    if exists (select from public.stories where story_id = any(tracks) and access_level <> 'subscriber') then
        raise exception 'Other playlist changed access';
    end if;

    perform public.save_story_playlist_items(gratis, tracks, tracks[2]);
    if exists (select from public.stories where story_id = any(tracks) and access_level <> 'free')
       or not exists (select from public.story_playlist_items where playlist_id = gratis
                      and story_id = tracks[2] and is_showcase and sort_order = 2) then
        raise exception 'Addition, ordering or showcase failed';
    end if;
    perform public.save_story_playlist_items(gratis, tracks[2:2]);
    begin
        perform public.save_story_playlist_items(gratis, array[gen_random_uuid()]);
        raise exception 'Invalid story accepted';
    exception when foreign_key_violation then null;
    end;
    if not exists (select from public.stories where story_id = tracks[1] and access_level = 'subscriber')
       or not exists (select from public.stories where story_id = tracks[2] and access_level = 'free')
       or not exists (select from public.story_playlist_items where playlist_id = gratis and story_id = tracks[2]) then
        raise exception 'Removal or rollback failed';
    end if;
    perform public.save_story_playlist_items(gratis, '{}'::uuid[]);
    if exists (select from public.stories where story_id = any(tracks) and access_level <> 'subscriber')
       or exists (select from public.story_playlist_items where playlist_id = gratis) then
        raise exception 'Clearing playlist failed';
    end if;
end;
$$;
rollback;
