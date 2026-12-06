-- MyLauncher 2.2: сервер статусів друзів на Supabase.
--
-- Як застосувати: Supabase -> SQL Editor -> New query -> вставити весь файл -> Run.
-- Файл можна запускати повторно: функції перезаписуються, таблиці й дані лишаються.
--
-- Як це влаштовано. Лаунчер не має доступу до таблиць напряму (RLS увімкнено, політик немає, права зняті).
-- Він викликає лише функції ml_* (Supabase надає їх як /rest/v1/rpc/<назва>). Особистий токен гравця
-- передається в тілі запиту, у базі лежить тільки його SHA-256. Статус друга бачать лише взаємні друзі.
-- Паролів, пошти та IP-адрес немає; для ліміту реєстрацій зберігається лише хеш IP на годину.

create table if not exists public.ml_users (
    id         text primary key,
    name       text not null,
    token_hash text not null unique,
    code       text not null unique,
    created    double precision not null,
    last_seen  double precision not null default 0,
    state      text not null default 'offline',
    place      text not null default 'menu',
    version    text not null default '',
    server     text not null default ''
);

create table if not exists public.ml_friends (
    a text not null references public.ml_users(id) on delete cascade,
    b text not null references public.ml_users(id) on delete cascade,
    primary key (a, b)
);

create table if not exists public.ml_requests (
    from_id text not null references public.ml_users(id) on delete cascade,
    to_id   text not null references public.ml_users(id) on delete cascade,
    primary key (from_id, to_id)
);

create table if not exists public.ml_reg_log (
    ip_hash text not null,
    at      double precision not null
);
create index if not exists ml_reg_log_idx on public.ml_reg_log (ip_hash, at);
create index if not exists ml_friends_b_idx on public.ml_friends (b);
create index if not exists ml_requests_to_idx on public.ml_requests (to_id);

alter table public.ml_users    enable row level security;
alter table public.ml_friends  enable row level security;
alter table public.ml_requests enable row level security;
alter table public.ml_reg_log  enable row level security;
revoke all on public.ml_users, public.ml_friends, public.ml_requests, public.ml_reg_log from public, anon, authenticated;

-- ---------------------------------------------------------------- внутрішні функції (не доступні з інтернету)

create or replace function public.ml_now() returns double precision
language sql stable as $$ select extract(epoch from clock_timestamp())::double precision $$;

create or replace function public.ml_auth(p_token text) returns text
language sql stable security definer set search_path = public as $$
    select id from public.ml_users
    where token_hash = encode(sha256(convert_to(coalesce(p_token, ''), 'UTF8')), 'hex')
$$;

-- Код друга: 8 символів без плутаних 0/O/1/I. 256 ділиться на 32, тому розподіл рівний.
create or replace function public.ml_new_code() returns text
language plpgsql volatile security definer set search_path = public as $$
declare
    alphabet constant text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    v_code text;
    v_raw bytea;
    i int;
begin
    loop
        v_raw := uuid_send(gen_random_uuid());
        v_code := '';
        for i in 0..7 loop
            v_code := v_code || substr(alphabet, (get_byte(v_raw, case when i < 6 then i else i + 3 end) % 32) + 1, 1);
        end loop;
        exit when not exists (select 1 from public.ml_users where code = v_code);
    end loop;
    return v_code;
end $$;

create or replace function public.ml_befriend(p_a text, p_b text) returns void
language sql volatile security definer set search_path = public as $$
    insert into public.ml_friends (a, b) values (p_a, p_b), (p_b, p_a) on conflict do nothing;
    delete from public.ml_requests where (from_id = p_a and to_id = p_b) or (from_id = p_b and to_id = p_a);
$$;

create or replace function public.ml_overview_for(p_id text) returns jsonb
language plpgsql stable security definer set search_path = public as $$
declare
    v_now double precision := public.ml_now();
    v_me record;
    v_friends jsonb;
    v_in jsonb;
    v_out jsonb;
begin
    select id, name, code into v_me from public.ml_users where id = p_id;
    select coalesce(jsonb_agg(x.j order by x.o, x.n), '[]'::jsonb) into v_friends from (
        select jsonb_build_object(
                   'id', q.id, 'name', q.name, 'online', q.online,
                   'state', case when q.online then q.state else 'offline' end,
                   'where', case when q.online then q.place else 'menu' end,
                   'version', case when q.online then q.version else '' end,
                   'server', case when q.online then q.server else '' end,
                   'last_seen', q.last_seen) as j,
               not q.online as o, lower(q.name) as n
        from (select u.*, (u.last_seen > 0 and v_now - u.last_seen <= 75 and u.state <> 'offline') as online
              from public.ml_friends f join public.ml_users u on u.id = f.b where f.a = p_id) q
    ) x;
    select coalesce(jsonb_agg(jsonb_build_object('id', u.id, 'name', u.name) order by u.name), '[]'::jsonb) into v_in
        from public.ml_requests r join public.ml_users u on u.id = r.from_id where r.to_id = p_id;
    select coalesce(jsonb_agg(jsonb_build_object('id', u.id, 'name', u.name) order by u.name), '[]'::jsonb) into v_out
        from public.ml_requests r join public.ml_users u on u.id = r.to_id where r.from_id = p_id;
    return jsonb_build_object(
        'now', v_now,
        'me', jsonb_build_object('id', v_me.id, 'name', v_me.name,
                                 'code', substr(v_me.code, 1, 4) || '-' || substr(v_me.code, 5)),
        'friends', v_friends, 'incoming', v_in, 'outgoing', v_out);
end $$;

-- Оновлення статусу. Повертає {"ok":true} або {"error":"..."} (HTTP завжди 200: клієнту так простіше).
create or replace function public.ml_presence_for(p_id text, p_status jsonb) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare
    v_state   text := coalesce(p_status ->> 'state', 'online');
    v_where   text := coalesce(p_status ->> 'where', 'menu');
    v_version text := coalesce(p_status ->> 'version', '');
    v_server  text := coalesce(p_status ->> 'server', '');
    v_name    text := nullif(btrim(coalesce(p_status ->> 'name', '')), '');
    v_now     double precision := public.ml_now();
begin
    if v_state not in ('online', 'playing', 'offline') or v_where not in ('menu', 'world', 'server') then
        return jsonb_build_object('error', 'bad_state');
    end if;
    if v_version <> '' and v_version !~ '^[A-Za-z0-9._+-]{1,80}$' then
        return jsonb_build_object('error', 'bad_version');
    end if;
    if v_server <> '' and v_server !~ '^[A-Za-z0-9._:\[\]-]{1,100}$' then
        return jsonb_build_object('error', 'bad_server');
    end if;
    if v_name is not null and (char_length(v_name) > 24 or v_name ~ '[[:cntrl:]<>]') then
        return jsonb_build_object('error', 'bad_name');
    end if;
    update public.ml_users set
        last_seen = v_now,
        state = v_state,
        place = case when v_state = 'playing' then v_where else 'menu' end,
        version = case when v_state = 'playing' then v_version else '' end,
        server = case when v_state = 'playing' and v_where = 'server' then v_server else '' end,
        name = coalesce(v_name, name)
    where id = p_id;
    return jsonb_build_object('ok', true, 'now', v_now);
end $$;

-- ---------------------------------------------------------------- API для лаунчера

create or replace function public.ml_register(p_name text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare
    v_name  text := btrim(coalesce(p_name, ''));
    v_now   double precision := public.ml_now();
    v_ip    text;
    v_hash  text;
    v_id    text := substr(replace(gen_random_uuid()::text, '-', ''), 1, 16);
    v_token text := replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', '');
    v_code  text;
begin
    if char_length(v_name) not between 1 and 24 or v_name ~ '[[:cntrl:]<>]' then
        return jsonb_build_object('error', 'bad_name');
    end if;

    -- ліміт: 10 реєстрацій за годину з однієї адреси (якщо Supabase передав її)
    v_ip := btrim(split_part(coalesce((nullif(current_setting('request.headers', true), '')::json) ->> 'x-forwarded-for', ''), ',', 1));
    if v_ip <> '' then
        v_hash := encode(sha256(convert_to(v_ip, 'UTF8')), 'hex');
        delete from public.ml_reg_log where at < v_now - 3600;
        if (select count(*) from public.ml_reg_log where ip_hash = v_hash) >= 10 then
            return jsonb_build_object('error', 'rate');
        end if;
        insert into public.ml_reg_log (ip_hash, at) values (v_hash, v_now);
    end if;

    -- акаунти без активності 180 днів видаляються
    delete from public.ml_users where case when last_seen > 0 then last_seen else created end < v_now - 180 * 86400;

    v_code := public.ml_new_code();
    insert into public.ml_users (id, name, token_hash, code, created)
    values (v_id, v_name, encode(sha256(convert_to(v_token, 'UTF8')), 'hex'), v_code, v_now);
    return jsonb_build_object('id', v_id, 'code', substr(v_code, 1, 4) || '-' || substr(v_code, 5),
                              'token', v_token, 'name', v_name);
end $$;

create or replace function public.ml_presence(p_token text, p_status jsonb) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare v_id text := public.ml_auth(p_token);
begin
    if v_id is null then return jsonb_build_object('error', 'unauthorized'); end if;
    return public.ml_presence_for(v_id, coalesce(p_status, '{}'::jsonb));
end $$;

create or replace function public.ml_overview(p_token text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare v_id text := public.ml_auth(p_token);
begin
    if v_id is null then return jsonb_build_object('error', 'unauthorized'); end if;
    return public.ml_overview_for(v_id);
end $$;

-- Статус і список друзів одним запитом: лаунчер викликає це раз на 30 секунд.
create or replace function public.ml_sync(p_token text, p_status jsonb) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare
    v_id text := public.ml_auth(p_token);
    v_res jsonb;
begin
    if v_id is null then return jsonb_build_object('error', 'unauthorized'); end if;
    v_res := public.ml_presence_for(v_id, coalesce(p_status, '{}'::jsonb));
    if v_res ? 'error' then return v_res; end if;
    return public.ml_overview_for(v_id);
end $$;

create or replace function public.ml_request(p_token text, p_code text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare
    v_me    text := public.ml_auth(p_token);
    v_code  text := regexp_replace(upper(coalesce(p_code, '')), '[^A-Z0-9]', '', 'g');
    v_other record;
begin
    if v_me is null then return jsonb_build_object('error', 'unauthorized'); end if;
    select id, name into v_other from public.ml_users where code = v_code;
    if v_other.id is null then return jsonb_build_object('error', 'not_found'); end if;
    if v_other.id = v_me then return jsonb_build_object('error', 'self'); end if;
    if exists (select 1 from public.ml_friends where a = v_me and b = v_other.id) then
        return jsonb_build_object('error', 'already');
    end if;
    if (select count(*) from public.ml_friends where a = v_me) >= 200 then
        return jsonb_build_object('error', 'limit');
    end if;
    if exists (select 1 from public.ml_requests where from_id = v_other.id and to_id = v_me) then
        perform public.ml_befriend(v_me, v_other.id);  -- він уже просив нас: це підтвердження
        return jsonb_build_object('result', 'friends', 'name', v_other.name);
    end if;
    insert into public.ml_requests (from_id, to_id) values (v_me, v_other.id) on conflict do nothing;
    return jsonb_build_object('result', 'pending', 'name', v_other.name);
end $$;

create or replace function public.ml_accept(p_token text, p_id text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare
    v_me    text := public.ml_auth(p_token);
    v_name  text;
begin
    if v_me is null then return jsonb_build_object('error', 'unauthorized'); end if;
    if not exists (select 1 from public.ml_requests where from_id = p_id and to_id = v_me) then
        return jsonb_build_object('error', 'not_found');
    end if;
    select name into v_name from public.ml_users where id = p_id;
    perform public.ml_befriend(v_me, p_id);
    return jsonb_build_object('result', 'friends', 'name', v_name);
end $$;

create or replace function public.ml_decline(p_token text, p_id text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare v_me text := public.ml_auth(p_token);
begin
    if v_me is null then return jsonb_build_object('error', 'unauthorized'); end if;
    delete from public.ml_requests where (from_id = v_me and to_id = p_id) or (from_id = p_id and to_id = v_me);
    return jsonb_build_object('ok', true);
end $$;

create or replace function public.ml_remove(p_token text, p_id text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare v_me text := public.ml_auth(p_token);
begin
    if v_me is null then return jsonb_build_object('error', 'unauthorized'); end if;
    delete from public.ml_friends where (a = v_me and b = p_id) or (a = p_id and b = v_me);
    return jsonb_build_object('ok', true);
end $$;

create or replace function public.ml_delete(p_token text) returns jsonb
language plpgsql volatile security definer set search_path = public as $$
declare v_me text := public.ml_auth(p_token);
begin
    if v_me is null then return jsonb_build_object('error', 'unauthorized'); end if;
    delete from public.ml_users where id = v_me;  -- друзі та запити видаляються каскадом
    return jsonb_build_object('ok', true);
end $$;

-- ---------------------------------------------------------------- права
-- Внутрішні функції закриті від усіх; назовні доступні лише ті, що викликає лаунчер.
revoke execute on function public.ml_now(), public.ml_auth(text), public.ml_new_code(),
    public.ml_befriend(text, text), public.ml_overview_for(text), public.ml_presence_for(text, jsonb)
    from public, anon, authenticated;

revoke execute on function public.ml_register(text), public.ml_presence(text, jsonb), public.ml_overview(text),
    public.ml_sync(text, jsonb), public.ml_request(text, text), public.ml_accept(text, text),
    public.ml_decline(text, text), public.ml_remove(text, text), public.ml_delete(text)
    from public;
grant execute on function public.ml_register(text), public.ml_presence(text, jsonb), public.ml_overview(text),
    public.ml_sync(text, jsonb), public.ml_request(text, text), public.ml_accept(text, text),
    public.ml_decline(text, text), public.ml_remove(text, text), public.ml_delete(text)
    to anon, authenticated;
