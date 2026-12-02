alter table public.story_playlists
    add column luister_featured_images jsonb not null default '[]'::jsonb
        constraint story_playlists_luister_featured_images_check check (
            jsonb_typeof(luister_featured_images) = 'array'
            and (luister_featured_images = '[]'::jsonb
                or (playlist_type = 'system' and system_key is not distinct from 'speellyste'))
        );

comment on column public.story_playlists.luister_featured_images is
    'Ordered images for /luister. Each image follows its visible afterPlaylistId section.';
