begin;

-- Reject stale or incomplete lists before changing any ranks.
create function public.reorder_story_characters(character_ids uuid[], expected_orders integer[])
returns void language plpgsql security invoker set search_path = '' as $$
begin
    lock table public.story_characters in share row exclusive mode;
    if cardinality(character_ids) is null or cardinality(character_ids) not between 2 and 1000
       or cardinality(expected_orders) is distinct from cardinality(character_ids)
       or cardinality(character_ids) <> (select count(*) from public.story_characters)
       or cardinality(character_ids) <> (
           select count(distinct c.character_id)
           from unnest(character_ids, expected_orders) as x(id, old_order)
           join public.story_characters c on c.character_id = x.id and c.sort_order = x.old_order
       ) then
        raise exception 'Character list changed';
    end if;

    update public.story_characters c set sort_order = x.position * 10, updated_at = now()
    from unnest(character_ids) with ordinality as x(id, position)
    where c.character_id = x.id and c.sort_order <> x.position * 10;
end;
$$;
revoke execute on function public.reorder_story_characters(uuid[], integer[]) from public, anon, authenticated;
grant execute on function public.reorder_story_characters(uuid[], integer[]) to service_role;
commit;
