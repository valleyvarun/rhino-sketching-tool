create or replace function public.crayon_download_total()
returns bigint
language sql
stable
security definer
set search_path = ''
as $$
  select count(*) from public.downloads;
$$;

revoke all on function public.crayon_download_total() from public;
grant execute on function public.crayon_download_total() to anon, authenticated;
