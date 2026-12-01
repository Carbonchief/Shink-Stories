-- Listener-specific collection. Its children come from the signed-in account.
insert into public.story_playlists (
    slug, title, description, playlist_type, system_key, sort_order, max_items,
    is_enabled, show_on_home, include_in_speellyste_carousel, show_showcase_image_on_luister_page
)
values (
    case when exists (select 1 from public.story_playlists where slug = 'my-stories' and system_key is distinct from 'my-stories')
        then 'my-stories-' || gen_random_uuid()::text else 'my-stories' end,
    'My Stories', 'Jou eie speellyste.', 'system', 'my-stories',
    coalesce((select sort_order from public.story_playlists where system_key = 'favourites'), 5) + 1,
    null, true, false, false, false
)
on conflict (system_key) where system_key is not null do nothing;
