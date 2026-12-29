-- Run as the admin backend's service_role against a migrated database.
-- The inner block rolls back its own writes, including timestamp and cache changes.
do $test$
declare
    original public.story_playlists%rowtype;
    saved public.story_playlists%rowtype;
begin
    select * into strict original from public.story_playlists
    where playlist_type = 'system' and system_key = 'nuwe-stories' for update;

    begin
        update public.story_playlists
        set logo_image_path = '/branding/test-logo-only.png'
        where playlist_id = original.playlist_id
        returning * into strict saved;
        if saved.logo_image_path is distinct from '/branding/test-logo-only.png'
           or saved.backdrop_image_path is distinct from original.backdrop_image_path
           or saved.showcase_image_path is distinct from original.showcase_image_path then
            raise exception 'Changing just the logo failed or changed another image';
        end if;

        update public.story_playlists
        set logo_image_path = '/branding/test-logo.png',
            backdrop_image_path = '/branding/test-backdrop.png',
            showcase_image_path = '/branding/test-card.png'
        where playlist_id = original.playlist_id;

        select * into strict saved from public.story_playlists where playlist_id = original.playlist_id;
        if saved.logo_image_path is distinct from '/branding/test-logo.png'
           or saved.backdrop_image_path is distinct from '/branding/test-backdrop.png'
           or saved.showcase_image_path is distinct from '/branding/test-card.png' then
            raise exception 'Playlist artwork did not save';
        end if;

        begin
            update public.story_playlists set title = title || ' test' where playlist_id = original.playlist_id;
            raise exception 'System playlist title protection failed';
        exception when insufficient_privilege then
            null;
        end;

        begin
            update public.story_playlists set logo_image_path = '/branding/test-logo.png'
            where playlist_type = 'system' and system_key = 'speellyste';
            raise exception 'Speellyste layout row protection failed or row missing';
        exception when insufficient_privilege then
            null;
        end;

        raise exception using errcode = 'Z9901', message = 'Roll back test artwork';
    exception when sqlstate 'Z9901' then
        null;
    end;

    select * into strict saved from public.story_playlists where playlist_id = original.playlist_id;
    if to_jsonb(saved) is distinct from to_jsonb(original) then
        raise exception 'Original playlist was not restored';
    end if;
end;
$test$;
