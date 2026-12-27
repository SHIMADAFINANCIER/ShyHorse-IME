#requires -Version 7.4
# Run with pwsh -File tests/cloud/Test-Cloud.ps1 on a machine with .NET 10
# and Docker running. No external database, deployment .env or user profile.
# On Windows, -RoundTrip runs the real desktop UI offscreen. -Preview also
# opens an isolated settings window using the same temporary entries.
param([switch] $Preview, [switch] $RoundTrip)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$output = Join-Path $root '.build/tests/cloud'
if ($Preview -and $RoundTrip) { throw '请只选择 -Preview 或 -RoundTrip。' }
if ($Preview -or $RoundTrip) {
    if (!$IsWindows) { throw '桌面预览和联调需要 Windows 与 WebView2 运行时。' }
    $uiTest = Join-Path $root '.build/tests/CloudUiTest.exe'
    # JS/CSS, the bridge and the profile codecs are embedded in the test EXE.
    # An older executable may understand a different HTTP contract. A content
    # stamp also works when source files were copied with preserved timestamps.
    $stamp = "$uiTest.inputs"
    $paths = 'src/settings','src/candidates','tests/settings/CloudUiTest.cs','tools/Build-Installer.ps1',
        'tools/Export-Profile.ps1','installer/Get-MafuVersion.ps1','lexicon/recommended.tsv'
    $inputs = foreach ($path in $paths) { Get-ChildItem -LiteralPath (Join-Path $root $path) -File -Recurse }
    $hashes = ($inputs | Sort-Object FullName | Get-FileHash).Hash -join ','
    $loader = Join-Path $root '.build/tests/WebView2Loader.dll'
    if (!(Test-Path -LiteralPath $uiTest -PathType Leaf) -or !(Test-Path -LiteralPath $loader -PathType Leaf) -or
        !(Test-Path -LiteralPath $stamp -PathType Leaf) -or
        [IO.File]::ReadAllText($stamp) -ne ($hashes + ',' + (Get-FileHash -LiteralPath $uiTest).Hash)) {
        Write-Output '正在编译本机体验程序。'
        & (Join-Path $root 'tools/Build-Installer.ps1')
        [IO.File]::WriteAllText($stamp, ($hashes + ',' + (Get-FileHash -LiteralPath $uiTest).Hash))
    }
}
dotnet build (Join-Path $root 'server/CloudApi.csproj') -c Release -o $output --nologo
if ($LASTEXITCODE) { throw 'CloudApi build failed.' }

$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$token = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $handler.UseProxy = $false
$http = [Net.Http.HttpClient]::new($handler)
$http.Timeout = [TimeSpan]::FromSeconds(20)
$server = $container = $null
$entries = '/api/v1/entries'
$imports = "$entries/imports"
$admin = '/admin/entries'

function Assert-CloudTest([bool] $Passed, [string] $Label) {
    if (!$Passed) { throw "Cloud API test failed: $Label" }
}

function Stop-TestApi {
    if ($script:server) {
        if (!$script:server.HasExited) {
            $script:server.Kill()
            $script:server.WaitForExit()
        }
        $script:server.Dispose()
        $script:server = $null
    }
}

function Start-TestApi([int] $UploadLimit = 120, [int] $ImportLimit = 120, [switch] $TrustProxy) {
    Stop-TestApi
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.ArgumentList.Add((Join-Path $output 'CloudApi.dll'))
    $start.ArgumentList.Add('--urls=http://127.0.0.1:0')
    $start.WorkingDirectory = $output
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.Environment['Mongo__Uri'] = "mongodb://test:${password}@127.0.0.1:${port}/?authSource=admin"
    $start.Environment['Mongo__Database'] = 'cloud_test'
    $start.Environment['AdminToken'] = $token
    $start.Environment['UploadsPerMinute'] = $UploadLimit.ToString()
    $start.Environment['ImportsPerMinute'] = $ImportLimit.ToString()
    $start.Environment['TrustProxy'] = $TrustProxy.ToString()
    $start.Environment['Logging__LogLevel__Microsoft.Hosting.Lifetime'] = 'Information'
    $script:server = [Diagnostics.Process]::Start($start)
    # Read the actual port chosen by Kestrel. Avoid printing logs that could include secrets.
    $stderr = $server.StandardError.ReadToEndAsync()
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $line = $server.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(60)).GetAwaiter().GetResult()
        if ($null -eq $line -or [DateTime]::UtcNow -gt $deadline) { throw 'CloudApi failed to start.' }
    } until ($line -match 'Now listening on: (http://127\.0\.0\.1:\d+)')
    $script:origin = $Matches[1]
    $stdout = $server.StandardOutput.ReadToEndAsync()
    $health = $http.GetAsync("$origin/healthz").GetAwaiter().GetResult()
    try { Assert-CloudTest ($health.StatusCode -eq 200) 'database ready' }
    finally { $health.Dispose() }
}

function Invoke-TestApi(
    [string] $Method, [string] $Path, [int] $Status = 200,
    [string] $Body, [switch] $Authorized, [switch] $Forwarded,
    [string] $Mime = 'application/json', [switch] $Raw
) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), "$origin$Path")
    $response = $null
    try {
        if ($Authorized) { $request.Headers.Add('Authorization', "Bearer $token") }
        if ($Forwarded) { $request.Headers.Add('X-Forwarded-For', '192.0.2.2') }
        if ($PSBoundParameters.ContainsKey('Body')) {
            $request.Content = [Net.Http.StringContent]::new($Body, [Text.Encoding]::UTF8, $Mime)
            if ($Status -eq 413) { $request.Headers.ExpectContinue = $true }
        }
        try { $response = $http.Send($request) }
        catch { throw "$Method $Path (expected $Status) failed: $($_.Exception.GetBaseException().Message)" }
        $actual = [int]$response.StatusCode
        Assert-CloudTest ($actual -eq $Status) "$Method $Path expected $Status, got $actual"
        if ($Status -eq 204) { return }
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        Assert-CloudTest (!$text.Contains($password) -and !$text.Contains($token)) 'response includes credentials'
        if ($Raw) { return $text }
        $result = ConvertFrom-Json -InputObject $text -AsHashtable
        if ($Status -ge 400) {
            Assert-CloudTest (![string]::IsNullOrWhiteSpace($result.message)) "error message $Status"
            return
        }
        return $result
    } finally {
        if ($response) { $response.Dispose() }
        $request.Dispose()
    }
}

function Assert-CloudJson([string] $Expected, [string] $Actual, [string] $Label) {
    $a = [Text.Json.Nodes.JsonNode]::Parse($Expected)
    $b = [Text.Json.Nodes.JsonNode]::Parse($Actual)
    Assert-CloudTest ([Text.Json.Nodes.JsonNode]::DeepEquals($a, $b)) $Label
}

function Invoke-ParallelPosts([string] $Path, [string] $Body) {
    $requests = foreach ($attempt in 1..6) {
        $content = [Net.Http.StringContent]::new($Body, [Text.Encoding]::UTF8, 'application/json')
        $http.PostAsync("$origin$Path", $content)
    }
    foreach ($task in $requests) {
        $reply = $task.GetAwaiter().GetResult()
        try {
            Assert-CloudTest ($reply.StatusCode -eq 200) "concurrent $Path"
            ConvertFrom-Json -InputObject $reply.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        } finally { $reply.Dispose() }
    }
}

function New-ImportBody([string[]] $Ids, [string] $EventId = [Guid]::NewGuid().ToString('N')) {
    ConvertTo-Json -Compress -InputObject @{ eventId = $EventId; ids = $Ids }
}

function Find-Entries([string] $Query, [int] $Page = 1) {
    Invoke-TestApi GET ("${entries}?page=$Page&q=" + [Uri]::EscapeDataString($Query))
}

# Four original sentences, six independent plans. Neither grids nor active
# or inactive cuts can introduce additional rows. Include non-unique offsets.
$sample = @'
{"format":"ShyHorse-IME.Dictionary","version":1,
 "groups":[{"id":1,"name":"对局示例"}],
 "records":[
    {"group":1,"word":"你家里人身体健康","py":"nijialirenshentijiankang","protected":false,
     "items":[{"text":"你+里人身体健康","enabled":true,"cuts":[1,2,4],
               "grid":[["你","你",0,0],["家","+",1,1],["里人","里人",2,2],["身体健康","身体健康",4,4]]},
              {"text":"身体健康","enabled":false,"cuts":[2],"grid":null},
              {"text":"家中","enabled":false,"cuts":[],"grid":[["家",null,1,null],[null,"中",null,1]]}]},
    {"group":1,"word":"操作","py":"caozuo","protected":true,"items":[]},
    {"group":1,"word":"集合","py":"jihe","protected":false,"items":[]},
    {"group":1,"word":"河道 河道","py":"hedaohedao","protected":false,
     "items":[{"text":"河道 有眼","enabled":true,"cuts":[3],
               "grid":[["河道","河道",0,0],[" "," ",2,2],["河道","有眼",3,3]]}]}]}
'@

try {
    # This is a throwaway, authenticated database with no host mount. Never
    # pass a credential on the docker CLI or reuse an existing container.
    $saved = $env:MONGO_INITDB_ROOT_PASSWORD
    try {
        $env:MONGO_INITDB_ROOT_PASSWORD = $password
        $container = docker run --detach --rm --publish 127.0.0.1::27017 --env MONGO_INITDB_ROOT_USERNAME=test `
            --env MONGO_INITDB_ROOT_PASSWORD mongo:8.0.40
        if ($LASTEXITCODE -or $container -cnotmatch '^[a-f0-9]{64}$') { throw 'Cannot start test MongoDB.' }
    } finally { $env:MONGO_INITDB_ROOT_PASSWORD = $saved }
    $endpoint = docker port $container 27017/tcp
    if ($LASTEXITCODE -or $endpoint -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Unexpected Docker port mapping.' }
    $port = $Matches[1]
    # The official image prints its init-complete line before the final mongod
    # starts accepting connections. Wait for an authenticated command on that
    # process instead of racing it (the bootstrap mongod is loopback-only).
    $probeScript = 'const a=db.getSiblingDB("admin");if(!a.auth("test",process.env.MONGO_INITDB_ROOT_PASSWORD).ok||!a.runCommand({ping:1}).ok)quit(1)'
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 500
        if ([DateTime]::UtcNow -gt $deadline) { throw 'MongoDB initialization timed out.' }
        $ready = & {
            $PSNativeCommandUseErrorActionPreference = $false
            docker exec $container mongosh --host ($container.Substring(0, 12)) --norc --quiet --eval $probeScript *> $null
            $LASTEXITCODE -eq 0
        }
    } until ($ready)

    if ($Preview -or $RoundTrip) {
        Start-TestApi
        Write-Output '正在本机验证示例词条的上传、搜索和导入。'
        & $uiTest --roundtrip $origin
        if ($LASTEXITCODE) { throw '桌面端与本机词条广场联调失败。' }
        if ($Preview) {
            Write-Output '本次预览使用独立词库。请保留此窗口，关闭设置后会自动移除临时数据库。'
            & $uiTest --preview $origin
            if ($LASTEXITCODE) { throw '词条广场预览失败。' }
        }
        return
    }

    # Seed one pre-square row in the isolated database. The new API must never
    # promote an earlier private library or expose it through the old route.
    $auth = 'db.getSiblingDB("admin").auth("test",process.env.MONGO_INITDB_ROOT_PASSWORD);db=db.getSiblingDB("cloud_test");'
    docker exec $container mongosh --norc --quiet --eval ($auth + 'db.shares.insertOne({Status:"published",Name:"旧版私有词库"})') | Out-Null
    if ($LASTEXITCODE) { throw 'Could not seed isolated old collection.' }
    Start-TestApi
    $null = Invoke-TestApi GET '/api/v1/shares' 404 -Raw
    Assert-CloudTest ((Invoke-TestApi GET $entries).items.Length -eq 0) 'legacy data stays private'

    $results = @(Invoke-ParallelPosts $entries $sample)
    Assert-CloudTest ($results.Length -eq 6 -and ($results.added | Measure-Object -Sum).Sum -eq 6 -and
        ($results.duplicates | Measure-Object -Sum).Sum -eq 30) 'concurrent deduplication and exact counts'
    $source = ConvertFrom-Json -InputObject $sample -AsHashtable
    $raw = Invoke-TestApi GET $entries -Raw
    $page = ConvertFrom-Json -InputObject $raw -AsHashtable
    $rows = $page.items
    Assert-CloudTest ($rows.Length -eq 6 -and $page.page -eq 1 -and !$page.hasMore -and
        @($rows.id | Sort-Object -Unique).Length -eq 6) 'six whole plans without extra segments'
    Assert-CloudTest ([regex]::Matches($raw, '"createdAt":"[0-9T:.-]+Z"').Count -eq 6) 'UTC creation times'
    foreach ($row in $rows) {
        Assert-CloudTest (($row.Keys | Sort-Object) -join ',' -ceq 'createdAt,id,imports,items,protected,py,word' -and
            $row.id -cmatch '^[a-f0-9]{24}$' -and $row.imports -eq 0 -and $row.items.Length -le 1) 'public field allowlist'
    }
    foreach ($record in $source.records) {
        $matchesForWord = @($rows | Where-Object { $_.word -ceq $record.word })
        Assert-CloudTest ($matchesForWord.Length -eq [Math]::Max(1, $record.items.Length)) 'only complete sentences'
        foreach ($row in $matchesForWord) {
            Assert-CloudTest ($row.py -ceq $record.py -and $row.protected -eq $record.protected) 'pinyin and protection'
        }
        # Concurrent identical uploads can win different upserts. Verify the
        # set of complete plans here and order separately on one bulk upload.
        $expected = @($record.items | Sort-Object text)
        $choices = @($matchesForWord.items | Sort-Object text)
        Assert-CloudJson (ConvertTo-Json -InputObject $expected -Depth 12) (ConvertTo-Json -InputObject $choices -Depth 12) 'choices, cuts, grid, spaces, offsets and nulls'
    }
    $renamed = $sample.Replace('对局示例', '词条广场')
    Assert-CloudJson '{"added":0,"duplicates":6}' (Invoke-TestApi POST $entries -Body $renamed -Raw) 'library names do not affect identity'
    $equivalent = $sample.Replace('["你","你",0,0]', '["你","你",-0,0]')
    Assert-CloudJson '{"added":0,"duplicates":6}' (Invoke-TestApi POST $entries -Body $equivalent -Raw) 'equivalent numeric offsets'
    foreach ($pair in @{ '对局示例'=0; '旧版私有词库'=0; '家里'=3; '你+'=1; 'nijiali'=3; 'caozuo'=1; '集合'=1; '.*'=0; '河道 有眼'=1 }.GetEnumerator()) {
        Assert-CloudTest ((Find-Entries $pair.Key).items.Length -eq $pair.Value) "literal search $($pair.Key)"
    }
    $private = 'if (db.entries.countDocuments()!==6 || db.shares.countDocuments()!==1 || /对局示例|词条广场|旧版私有词库|uploader|127\.0\.0\.1/i.test(JSON.stringify(db.entries.find().toArray()))) quit(1);'
    docker exec $container mongosh --norc --quiet --eval ($auth + $private) | Out-Null
    if ($LASTEXITCODE) { throw 'Unexpected fields in MongoDB or modified legacy records.' }
    Write-Output 'PASS cold start, isolated legacy data, concurrent deduplication, full sentences, search and privacy'

    $latest = (Invoke-TestApi GET "${entries}?sort=new").items
    $one, $two = $latest[-1].id, $latest[-2].id
    $eventId = [Guid]::NewGuid().ToString('N')
    $eventBody = New-ImportBody @($one, $two) $eventId
    $events = @(Invoke-ParallelPosts $imports $eventBody)
    Assert-CloudTest ($events.Length -eq 6 -and ($events.counted | Measure-Object -Sum).Sum -eq 2) 'concurrent import idempotency'
    Assert-CloudJson '{"counted":0}' (Invoke-TestApi POST $imports -Body (New-ImportBody @($two,$one) $eventId) -Raw) 'reordered replay'
    Invoke-TestApi POST $imports 409 -Body (New-ImportBody $one $eventId)
    $unknown = 'f' * 24
    Assert-CloudJson '{"counted":1}' (Invoke-TestApi POST $imports -Body (New-ImportBody @($one,$unknown)) -Raw) 'missing entry excluded'
    Assert-CloudJson '{"counted":0}' (Invoke-TestApi POST $imports -Body (New-ImportBody $unknown) -Raw) 'missing entry only'
    $ranked = Invoke-TestApi GET $entries -Raw
    $hot = (ConvertFrom-Json -InputObject $ranked -AsHashtable).items
    Assert-CloudTest ($hot[0].id -eq $one -and $hot[0].imports -eq 2 -and $hot[1].id -eq $two -and
        $hot[1].imports -eq 1 -and ($hot[2..5].id -join ',') -eq ($latest[0..3].id -join ',')) 'default hot ordering, newest tie-break'
    Assert-CloudJson $ranked (Invoke-TestApi GET "${entries}?sort=hot" -Raw) 'default hot order'
    Assert-CloudTest (((Invoke-TestApi GET "${entries}?sort=new").items.id -join ',') -eq ($latest.id -join ',')) 'new order unaffected'
    Start-TestApi
    Assert-CloudJson '{"counted":0}' (Invoke-TestApi POST $imports -Body $eventBody -Raw) 'idempotency survives API restart'
    Assert-CloudJson $ranked (Invoke-TestApi GET $entries -Raw) 'persistent ranking and fields after restart'
    Write-Output 'PASS real import events, idempotency, stable hot and new order, restart persistence'

    Invoke-TestApi GET $admin 401
    Invoke-TestApi GET "$admin/$one" 401
    Invoke-TestApi DELETE "$admin/$one" 401
    Invoke-TestApi GET $admin 401 -Authorized -Forwarded
    Invoke-TestApi GET "$admin/not-an-id" 404 -Authorized
    Assert-CloudJson $ranked (Invoke-TestApi GET "${admin}?sort=hot" -Authorized -Raw) 'admin list'
    $detail = Invoke-TestApi GET "$admin/$two" -Authorized
    Assert-CloudTest ($detail.id -eq $two -and $detail.imports -eq 1) 'admin detail'
    Invoke-TestApi DELETE "$admin/$two" 204 -Authorized
    Invoke-TestApi DELETE "$admin/$two" 404 -Authorized
    Invoke-TestApi GET "$admin/$two" 404 -Authorized
    Assert-CloudTest ((Invoke-TestApi GET $entries).items.Length -eq 5) 'removal of one plan'
    Assert-CloudJson '{"added":1,"duplicates":5}' (Invoke-TestApi POST $entries -Body $sample -Raw) 'mixed upload after removal'
    $recent = (Invoke-TestApi GET "${entries}?sort=new").items[0]
    Assert-CloudTest ($recent.id -ne $two -and $recent.imports -eq 0 -and $recent.word -eq $detail.word -and
        (Invoke-TestApi GET $entries).items[0].id -eq $one) 'new identity and independent popularity after removal'
    Write-Output 'PASS admin authorization, removal, restore by re-upload, per-plan duplicates'

    # Simulate a crash after the durable event insert but before updating the
    # popularity counter. Restart must apply the event without a client retry.
    Stop-TestApi
    $pendingId = [Guid]::NewGuid().ToString('N')
    $pending = "const id=ObjectId('$one');db.importEvents.insertOne({_id:'$pendingId',Request:[id],Ids:[id],Pending:true});"
    docker exec $container mongosh --norc --quiet --eval ($auth + $pending) | Out-Null
    if ($LASTEXITCODE) { throw 'Could not create the interrupted event fixture.' }
    Start-TestApi
    Assert-CloudTest ((Invoke-TestApi GET "$admin/$one" -Authorized).imports -eq 3) 'repair interrupted import event'
    Assert-CloudJson '{"counted":0}' (Invoke-TestApi POST $imports -Body (New-ImportBody $one $pendingId) -Raw) 'no second count after repair'
    Write-Output 'PASS recovery of interrupted import events'

    $beforeOutage = Invoke-TestApi GET $entries -Raw

    docker pause $container | Out-Null
    if ($LASTEXITCODE) { throw 'Could not pause test MongoDB.' }
    try {
        Invoke-TestApi GET '/healthz' 503
        Invoke-TestApi GET $entries 503
    } finally {
        docker unpause $container | Out-Null
        if ($LASTEXITCODE) { throw 'Could not resume test MongoDB.' }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $probe = $http.GetAsync("$origin/healthz").GetAwaiter().GetResult()
        $ready = $probe.StatusCode -eq 200
        $probe.Dispose()
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Database recovery timed out.' }
        if (!$ready) { Start-Sleep -Milliseconds 300 }
    } until ($ready)
    Assert-CloudJson $beforeOutage (Invoke-TestApi GET $entries -Raw) 'no data loss after database recovery'
    Write-Output 'PASS real database outage, 503 response and automatic recovery'

    Invoke-TestApi GET "${entries}?sort=unsupported" 400
    Invoke-TestApi GET "${entries}?page=0" 400
    Invoke-TestApi GET "${entries}?page=10001" 400
    Invoke-TestApi GET ("${entries}?q=" + ('a' * 65)) 400
    Invoke-TestApi POST $entries 415 -Body $sample -Mime 'text/plain'
    Invoke-TestApi POST $entries 413 -Body ($sample + (' ' * 2MB))
    Invoke-TestApi POST $imports 415 -Body $eventBody -Mime 'text/plain'
    Invoke-TestApi POST $imports 413 -Body ($eventBody + (' ' * 4KB))
    $invalidEvents = @(
        '{}'
        (New-ImportBody @())
        (New-ImportBody @($one,$one))
        (New-ImportBody ('A' * 24))
        (New-ImportBody $one ('A' * 32))
        (New-ImportBody $one ('a' * 31))
        (New-ImportBody $one 'bad')
        (New-ImportBody @(1..11 | ForEach-Object { $_.ToString('x24') }))
        $eventBody.Replace('"ids":', '"uploader":"private","ids":')
    )
    foreach ($invalid in $invalidEvents) { Invoke-TestApi POST $imports 400 -Body $invalid }
    $bad = @(
        '{'
        $sample.Replace('"version":1', '"version":2')
        $sample.Replace('"version":1', '"version":1,"version":1')
        $sample.Replace('"version":1', '"version":1,"quick":[]')
        $sample.Replace('"name":', '"uploader":"private","name":')
        $sample.Replace('"py":"jihe"', '"py":"jihe","keys":[]')
        $sample.Replace('"grid":null', '"grid":null,"secret":"private"')
        $sample.Replace('"group":1', '"group":2')
        $sample.Replace('"id":1', '"id":2')
        $sample.Replace('"items":[]', '"items":null')
        $sample.Replace('"grid":null', '"grid":[null]')
        $sample.Replace('"对局示例"', '"全部词库"')
        $sample.Replace('"集合"', '"操作"')
        $sample.Replace('"集合"', '"🐉"')
        $sample.Replace('caozuo', 'cao-zuo')
        $sample.Replace('[1,2,4]', '[1,1,4]')
        $sample.Replace('[1,2,4]', '[1,2,8]')
        $sample.Replace('["家","+",1,1]', '["家","+",0,1]')
        $sample.Replace('["家","+",1,1]', '["家","+",1]')
        $sample.Replace('["家","+",1,1]', '["家","+",1,"1"]')
        $sample.Replace('["家","+",1,1]', '["家","+",1,1,1]')
        $sample.Replace('["家","+",1,1]', '[false,"+",1,1]')
        $sample.Replace('"text":"身体健康"', '"text":"你+里人身体健康"')
    )
    foreach ($body in $bad) { Invoke-TestApi POST $entries 400 -Body $body }
    Assert-CloudJson $beforeOutage (Invoke-TestApi GET $entries -Raw) 'no changes from rejected uploads or events'

    # A single change to any data field defines a new choice. Preserve edited
    # but disabled cuts and distinguish the two occurrences of 河道 by offset.
    $single = ConvertFrom-Json -InputObject $sample -AsHashtable
    $single.records = @($single.records[0])
    $single.records[0].items = @($single.records[0].items[1])
    $body = ConvertTo-Json -InputObject $single -Depth 12 -Compress
    Assert-CloudJson '{"added":0,"duplicates":1}' (Invoke-TestApi POST $entries -Body $body -Raw) 'one plan versus whole upload'
    $variants = @(
        $body.Replace('你家里人身体健康','身体健康祝福')
        $body.Replace('nijialirenshentijiankang','njlrstjk')
        $body.Replace('"protected":false','"protected":true')
        $body.Replace('"text":"身体健康"','"text":"身体平安"')
        $body.Replace('"enabled":false','"enabled":true')
        $body.Replace('"cuts":[2]','"cuts":[1]')
        $body.Replace('"grid":null','"grid":[["身体","身体",4,0]]')
    )
    foreach ($variant in $variants) {
        Assert-CloudJson '{"added":1,"duplicates":0}' (Invoke-TestApi POST $entries -Body $variant -Raw) 'independent full-plan identity'
    }
    $otherOffset = $sample.Replace('["河道","有眼",3,3]', '["河道","有眼",0,3]')
    Assert-CloudJson '{"added":1,"duplicates":5}' (Invoke-TestApi POST $entries -Body $otherOffset -Raw) 'offset-only edit'
    Write-Output 'PASS strict input validation, private data rejection and all deduplication fields'

    $large = ConvertFrom-Json -InputObject $sample -AsHashtable
    $large.records = @()
    Invoke-TestApi POST $entries 400 -Body (ConvertTo-Json $large -Compress -Depth 12)
    $large.records = @(foreach ($n in 1..2000) {
        @{ group=1; word="原词$n"; py=''; protected=$false; items=@() }
    })
    $large.records[0].items = @(foreach ($n in 1..32) {
        @{ text="替写$n"; enabled=$false; cuts=@(); grid=$null }
    })
    $batch = ConvertTo-Json $large -Compress -Depth 12
    $large.records[0].items += @{ text='另一种'; enabled=$false; cuts=@(); grid=$null }
    Invoke-TestApi POST $entries 400 -Body (ConvertTo-Json $large -Compress -Depth 12)
    $large.records[0].items = @()
    $large.records += @{ group=1; word='另一个'; py=''; protected=$false; items=@() }
    Invoke-TestApi POST $entries 400 -Body (ConvertTo-Json $large -Compress -Depth 12)
    Assert-CloudTest ((Find-Entries '原词').items.Length -eq 0) 'invalid batches did not partially insert rows'
    Assert-CloudJson '{"added":2031,"duplicates":0}' (Invoke-TestApi POST $entries -Body $batch -Raw) '2000 words and 32 alternatives'
    Assert-CloudJson '{"added":0,"duplicates":2031}' (Invoke-TestApi POST $entries -Body $batch -Raw) 'large batch replay'
    $first = Find-Entries '原词'
    $second = Find-Entries '原词' 2
    $last = Find-Entries '原词' 204
    Assert-CloudTest (($first.items.items.text -join ',') -eq ((1..10 | ForEach-Object { "替写$_" }) -join ',')) 'source order of tied alternatives'
    Assert-CloudTest ($first.hasMore -and $first.items.Length -eq 10 -and $last.items.Length -eq 1 -and !$last.hasMore -and
        @(($first.items.id + $second.items.id) | Sort-Object -Unique).Length -eq 20) 'pagination and total plans'
    Assert-CloudJson '{"counted":10}' (Invoke-TestApi POST $imports -Body (New-ImportBody $second.items.id) -Raw) 'full page import'
    Assert-CloudTest (((Find-Entries '原词').items.id -join ',') -eq ($second.items.id -join ',')) 'full page ranking'
    Write-Output 'PASS upload boundaries, large batches, pagination and 10-entry import'

    Start-TestApi -UploadLimit 1 -ImportLimit 1 -TrustProxy
    $null = Invoke-TestApi POST $entries -Body $sample
    Invoke-TestApi POST $entries 429 -Body $sample
    $null = Invoke-TestApi POST $entries -Body $sample -Forwarded
    Invoke-TestApi POST $entries 429 -Body $sample -Forwarded
    $null = Invoke-TestApi POST $imports -Body (New-ImportBody $one)
    Invoke-TestApi POST $imports 429 -Body (New-ImportBody $one)
    Invoke-TestApi GET $admin 401 -Authorized -Forwarded
    $null = Invoke-TestApi GET $entries
    Write-Output 'PASS independent upload and count limits, forwarded address isolation'
} finally {
    try { Stop-TestApi }
    finally {
        $http.Dispose()
        if ($container -cmatch '^[a-f0-9]{64}$') {
            docker stop --time 10 $container | Out-Null
            if ($LASTEXITCODE) { throw 'Could not stop the test MongoDB container.' }
        }
    }
}
