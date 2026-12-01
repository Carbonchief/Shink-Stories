-- Run against a local migrated database with at least two published audio stories.
\set ON_ERROR_STOP on
begin;
do $$
declare
    owner_email text := gen_random_uuid()::text || '@example.test';
    tracks text[];
    original record;
    latest record;
begin
    select array(select slug from public.stories where status = 'published' and deleted_at is null
        and coalesce(story_type, 'story') <> 'video' order by slug limit 2) into tracks;
    if cardinality(tracks) <> 2 then raise exception 'Two audio fixtures are required'; end if;
    select * into strict original from public.save_subscriber_playlist_versioned(
        owner_email, null, 'Before', tracks[1:1], null);
    if original.revision is null then raise exception 'Missing initial revision'; end if;
    perform public.append_subscriber_playlist_story(owner_email, original.playlist_id, tracks[2]);

    begin
        perform public.save_subscriber_playlist_versioned(owner_email, original.playlist_id,
            'Stale rename', original.story_slugs, original.revision);
        raise exception 'Stale edit succeeded';
    exception when sqlstate 'PT409' then null;
    end;
    begin
        perform public.save_subscriber_playlist(owner_email, original.playlist_id, 'Legacy blind edit', original.story_slugs);
        raise exception 'Legacy client overwrote a versioned playlist';
    exception when sqlstate 'PT409' then null;
    end;
    select * into strict latest from public.get_subscriber_playlists_versioned(owner_email, original.playlist_id);
    if latest.title <> 'Before' or latest.story_slugs <> tracks or latest.revision = original.revision then
        raise exception 'Stale edit changed the playlist or the append did not advance its revision';
    end if;
    select * into strict latest from public.save_subscriber_playlist_versioned(owner_email, original.playlist_id,
        'Fresh rename', tracks, latest.revision);
    if latest.title <> 'Fresh rename' or latest.story_slugs <> tracks then raise exception 'Fresh edit failed'; end if;

    begin
        perform public.save_subscriber_playlist_versioned('another-' || owner_email, original.playlist_id,
            'Wrong account', tracks, latest.revision);
        raise exception 'Cross-account edit succeeded';
    exception when sqlstate 'PT404' then null;
    end;
end;
$$;
rollback;
