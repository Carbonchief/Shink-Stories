begin;
create table public.store_collections (
    slug text primary key check (slug ~ '^[a-z0-9]+(-[a-z0-9]+)*$'),
    name text not null check (name = btrim(name) and length(name) between 1 and 60)
);
create unique index store_collections_name_unique on public.store_collections (lower(name));
insert into public.store_collections (slug, name) values
    ('kinderboeke', 'Kinderboeke'), ('storietjommies', 'StorieTjommies'), ('pakkette', 'Pakkette');

alter table public.store_collections enable row level security;
revoke all on public.store_collections from public, anon, authenticated;
grant select on public.store_collections to anon, authenticated;
grant select, insert on public.store_collections to service_role;
create policy store_collections_read on public.store_collections for select using (true);
create policy store_collections_insert on public.store_collections for insert to service_role with check (true);

alter table public.store_products
    drop constraint store_products_collection_slug_check,
    add constraint store_products_collection_fk foreign key (collection_slug) references public.store_collections(slug);

-- Reject stale or incomplete lists before changing any ranks.
create function public.reorder_store_products(product_ids uuid[], expected_orders integer[])
returns void language plpgsql security invoker set search_path = '' as $$
begin
    lock table public.store_products in share row exclusive mode;
    if cardinality(product_ids) is null or cardinality(product_ids) not between 1 and 1000
       or cardinality(expected_orders) is distinct from cardinality(product_ids)
       or cardinality(product_ids) <> (select count(*) from public.store_products)
       or cardinality(product_ids) <> (
           select count(distinct p.store_product_id)
           from unnest(product_ids, expected_orders) as x(id, old_order)
           join public.store_products p on p.store_product_id = x.id and p.sort_order = x.old_order
       ) then
        raise exception 'Product list changed';
    end if;

    update public.store_products p set sort_order = x.position * 10, updated_at = now()
    from unnest(product_ids) with ordinality as x(id, position)
    where p.store_product_id = x.id and p.sort_order <> x.position * 10;
end;
$$;
revoke execute on function public.reorder_store_products(uuid[], integer[]) from public, anon, authenticated;
grant execute on function public.reorder_store_products(uuid[], integer[]) to service_role;
commit;
