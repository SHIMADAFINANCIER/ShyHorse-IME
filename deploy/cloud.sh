#!/usr/bin/env bash
# Ubuntu 24.04. Run from a trusted deployment archive on the server.
set -Eeuo pipefail
umask 077
cd -- "$(dirname -- "$0")"
unset MATOU_ROOT_PASSWORD MATOU_DB_PASSWORD MATOU_ADMIN_TOKEN MATOU_DOMAIN MATOU_DATABASE

fail() { echo "$*" >&2; exit 1; }
dc() { docker compose -p shyhorse-cloud -f compose.yaml --env-file .env "$@"; }
admin() { dc exec -T api dotnet admin/Admin.dll "$@"; }
valid_domain() {
    local re='^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$'
    local reserved='(^|\.)example\.(com|net|org)$|\.(invalid|local|localhost|test|example)$'
    [[ ${#1} -le 253 && $1 =~ $re && ! $1 =~ $reserved ]] ||
        fail "请填写自己的公网域名，只填域名，不要带协议、路径或端口。"
}
install_site() {
    valid_domain "$1"
    [[ $(uname -m) == x86_64 ]] && grep -qw avx /proc/cpuinfo ||
        fail "此部署包面向支持 AVX 的 x86_64 服务器。"
    getent ahostsv4 "$1" >/dev/null || fail "未查到 $1 的 IPv4 地址，请先配置 DNS 记录。"
    if [[ -e .env ]]; then
        grep -Fxq "MATOU_DOMAIN=$1" .env ||
            fail "已存在其他站点配置，请核对 deploy/.env 并保留原密码。"
        return
    fi
    local volumes root app token
    volumes=$(docker volume ls --format '{{.Name}}')
    if grep -Fxq shyhorse-cloud_mongo_data <<<"$volumes"; then
        fail "已存在数据库卷。请恢复原 deploy/.env，不能重新生成密码。"
    fi
    root=$(openssl rand -hex 32)
    app=$(openssl rand -hex 32)
    token=$(openssl rand -hex 32)
    (set -o noclobber
     printf 'MATOU_DOMAIN=%s\nMATOU_ROOT_PASSWORD=%s\nMATOU_DB_PASSWORD=%s\nMATOU_ADMIN_TOKEN=%s\n' \
       "$1" "$root" "$app" "$token" > .env)
    echo "已生成 deploy/.env。请加密保管备份，切勿公开。"
}
check_site() {
    local origin="https://$domain" status
    local client=(curl -sS --noproxy '*' --max-time 10 --resolve "$domain:443:127.0.0.1")
    admin health
    "${client[@]}" -f --retry 8 --retry-all-errors --retry-delay 5 "$origin/healthz" |
        grep -Fq '"status":"ok"' || fail "HTTPS 就绪检查失败。请核实域名、端口与证书，稍后重试 check。"
    "${client[@]}" -f "$origin/api/v1/entries?sort=hot&page=1" | grep -F '"items":' >/dev/null ||
        fail "未取得词条广场列表。"
    status=$("${client[@]}" -o /dev/null -w '%{http_code}' "$origin/admin/entries")
    [[ $status == 404 ]] || fail "管理路径未按预期隔离，请暂缓发布。"
    echo "本机 HTTPS、数据库、词条广场及管理路径检查通过。请再从 Windows 验证 $origin/healthz"
}
start_site() {
    chmod 644 mongo-init.js caddy/Caddyfile
    if [[ -f images.tar ]]; then
        docker image load --input images.tar
        dc up -d --no-build --pull never --wait --wait-timeout 180
    else
        dc build api
        dc up -d --no-build --wait --wait-timeout 180
    fi
    dc exec -T caddy caddy reload --config /etc/caddy/Caddyfile
    check_site
}

# MongoDB tools read their password from a private file in the container.
# Command lines and stdout stay free of credentials and diagnostic chatter.
db_tool() {
    local auth_db=$1
    shift
    dc exec -T mongo bash -euc '
        umask 077
        file=$(mktemp)
        trap "rm -f -- $file" EXIT
        printf "password: %s\n" "$MATOU_DB_PASSWORD" > "$file"
        export GOMAXPROCS=1 GOMEMLIMIT=64MiB
        "$@" --username shyhorse --config "$file"
    ' -- "$@" --authenticationDatabase "$auth_db"
}
verify_database() {
    dc exec -T mongo mongosh --quiet --norc --eval "
        const d = db.getSiblingDB('$1');
        d.auth('shyhorse', process.env.MATOU_DB_PASSWORD);
        const names = d.getCollectionNames().filter(n =>
            n !== 'shares' && !n.startsWith('restore_') && !n.startsWith('rollback_'));
        if (names.sort().join() !== 'entries,importEvents') quit(1);
        if (!d.entries.getIndexes().some(i => i.unique && i.key.Digest === 1)) quit(1);
        if (!d.importEvents.getIndexes().some(i => i.key._id === 1)) quit(1);
        print('数据库 $1，方案 ' + d.entries.countDocuments({}) +
              ' 条，导入事件 ' + d.importEvents.countDocuments({}) + ' 条。')"
}
resume_api() { dc up -d --no-build --no-deps --no-recreate --wait --wait-timeout 100 api; }
pause_api() {
    [[ $(dc exec -T api printenv Mongo__Database) == "$database" ]] ||
        fail "API 未运行或数据库配置不一致，请检查目录和 deploy/.env。"
    trap resume_api EXIT
    dc stop api
}
backup() {
    mkdir -p backups
    local archive="backups/$(date -u +%Y%m%dT%H%M%SZ)-$(openssl rand -hex 4).archive.gz"
    pause_api
    # The two collections must describe the same set of completed imports.
    verify_database "$database"
    db_tool "$database" mongodump --db "$database" --archive --gzip --numParallelCollections=1 \
        --excludeCollection=shares --excludeCollectionsWithPrefix=restore_ \
        --excludeCollectionsWithPrefix=rollback_ > "$archive.tmp"
    [[ -s $archive.tmp ]] || fail "未生成备份。"
    mv -- "$archive.tmp" "$archive"
    (cd backups && sha256sum "${archive##*/}" > "${archive##*/}.sha256")
    echo "备份和校验文件已保存到 deploy/$archive 和同名 .sha256 文件。"
}
restore() {
    local archive=$1 staging hash
    [[ -s $archive && -s $archive.sha256 ]] || fail "请指定可信备份及其同目录校验文件。"
    hash=$(sha256sum < "$archive")
    [[ ${hash%% *} == "$(cut -d' ' -f1 < "$archive.sha256")" ]] || fail "校验不通过，已停止恢复。"
    staging="shyhorse_restore_$(openssl rand -hex 10)"
    pause_api
    # Give a new, empty database its own readWrite user. Neither the API nor
    # mongorestore uses the root account. No live collection is overwritten.
    dc exec -T mongo mongosh --quiet --norc --eval "
        db.getSiblingDB('admin').auth(process.env.MONGO_INITDB_ROOT_USERNAME,
                                      process.env.MONGO_INITDB_ROOT_PASSWORD);
        const d = db.getSiblingDB('$staging');
        if (d.getUser('shyhorse') || d.getCollectionNames().length) quit(1);
        d.createUser({user:'shyhorse',pwd:process.env.MATOU_DB_PASSWORD,
                      roles:[{role:'readWrite',db:'$staging'}]})"
    db_tool "$staging" mongorestore --archive --gzip --stopOnError --numParallelCollections=1 \
        --numInsertionWorkersPerCollection=1 --nsInclude='*.entries' --nsInclude='*.importEvents' \
        --nsFrom='$source$.$name$' --nsTo="$staging."'$name$' < "$archive"
    verify_database "$staging"
    echo "在线数据库尚未变化。核对后如需切换，运行 sudo bash deploy/cloud.sh activate $staging --confirm"
}
set_database() {
    local next
    next=$(mktemp .env.XXXXXXXX)
    awk -v db="$1" '!/^MATOU_DATABASE=/ { print } END { print "MATOU_DATABASE=" db }' .env > "$next"
    mv -- "$next" .env
}
switch_api() {
    dc up -d --no-build --pull never --no-deps --force-recreate --wait --wait-timeout 100 api
}
activate() {
    local target=$1
    [[ $target =~ ^shyhorse(_restore_[0-9a-f]{20})?$ && $target != "$database" && $2 == --confirm ]] ||
        fail "请输入不同的有效数据库名，并在末尾加 --confirm。"
    verify_database "$target"
    echo "原库 $database 保留。需要回退时运行 sudo bash deploy/cloud.sh activate $database --confirm"
    # Switch both collections together. The API always sees a whole database,
    # even if the operator loses the SSH connection partway through.
    set_database "$target"
    if ! switch_api; then
        set_database "$database"
        switch_api || fail "API 启动失败，已还原配置，请检查服务。"
        fail "新库启动失败，已切回 $database。"
    fi
    echo "已切换到 $target，请更新 deploy/.env 的加密备份。"
}

action=${1:-help}
case "$action" in
    install|up|check|status|logs|list|show|delete|backup|restore|activate|stop) ;;
    *) echo "用法见 docs/cloud.md。首次部署请使用 sudo bash deploy/cloud.sh install 你的域名"; exit 2 ;;
esac
exec 9>.cloud.lock
flock -n 9 || fail "另一个部署或备份操作正在进行，请稍候。"
docker compose version >/dev/null || fail "需要 Docker Compose 插件。"
docker info >/dev/null || fail "无法连接 Docker，请检查服务及权限。"
if [[ $action == install ]]; then install_site "${2:-}"; fi
[[ -s .env && ! -L .env ]] || fail "请先安装或恢复原 deploy/.env。"
chmod 600 .env
domain=$(sed -n 's/^MATOU_DOMAIN=//p' .env)
valid_domain "$domain"
database=$(sed -n 's/^MATOU_DATABASE=//p' .env)
database=${database:-shyhorse}
[[ $database =~ ^shyhorse(_restore_[0-9a-f]{20})?$ ]] || fail "当前数据库配置异常，请核对 deploy/.env。"
for key in MATOU_DB_PASSWORD MATOU_ROOT_PASSWORD MATOU_ADMIN_TOKEN; do
    grep -Eq "^$key=[0-9a-f]{64}$" .env || fail "$key 格式异常，请恢复原 deploy/.env。"
done
dc config --quiet
case "$action" in
    install|up) start_site ;;
    check) check_site ;;
    status) dc ps -a ;;
    logs) dc logs --tail=60 ;;
    stop) dc stop ;;
    list) admin list "${2:-1}" "${3:-}" ;;
    show|delete)
        [[ ${2:-} =~ ^[0-9a-f]{24}$ ]] || fail "请填写 24 位方案 ID。"
        if [[ $action == delete && ${3:-} != --confirm ]]; then
            fail "删除会从词条广场下架这个方案。确认后在末尾加 --confirm。"
        fi
        admin "$action" "$2" ;;
    backup) backup ;;
    restore) restore "${2:-}" ;;
    activate) activate "${2:-}" "${3:-}" ;;
esac
