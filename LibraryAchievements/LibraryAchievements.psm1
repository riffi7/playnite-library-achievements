if (!('LibraryAchievements.AchievementPanel' -as [type])) {
    [void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'AchievementPanel.dll')))
}
$script:steamPlugin = 'cb91dfc9-b977-43bf-8e70-55f46e410fab'

function GetGameMenuItems($eventArgs) {
    if ($eventArgs.Games.Count -ne 1) { return }
    foreach ($entry in @(
        @('Achievements', 'Show-LibraryAchievements'),
        @('Link Steam app ID...', 'Set-AchievementLink')
    )) {
        $item = New-Object Playnite.SDK.Plugins.ScriptGameMenuItem
        if ($entry[1] -eq 'Set-AchievementLink') { $item.MenuSection = 'Achievement settings' }
        $item.Description = $entry[0]
        $item.FunctionName = $entry[1]
        $item
    }
}

function Get-LinkPath($game) {
    Join-Path $PlayniteApi.Paths.ExtensionsDataPath ("LibraryAchievements_94e64071-d90d-4227-975a-967cccf5c311\{0}.txt" -f $game.Id)
}

function Get-AppId($game) {
    $link = Get-LinkPath $game
    if (Test-Path -LiteralPath $link) {
        $saved = (Get-Content -Raw -LiteralPath $link).Trim()
        if ($saved -match '^[1-9][0-9]{0,9}$') { return $saved }
    }
    if ($game.PluginId -eq $script:steamPlugin -and $game.GameId -match '^[1-9][0-9]{0,9}$') { return $game.GameId }
    if ($game.InstallDirectory) {
        $file = Join-Path $game.InstallDirectory 'steam_appid.txt'
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            $value = (Get-Content -LiteralPath $file -Raw).Trim()
            if ($value -match '^[1-9][0-9]{0,9}$') { return $value }
        }
    }
    foreach ($url in $game.Links.Url) {
        if ($url -match '^https?://store\.steampowered\.com/app/([1-9][0-9]{0,9})(?:/|$)') { return $Matches[1] }
    }
}

function Set-AchievementLink($eventArgs) {
    $game = $eventArgs.Games[0]
    $answer = $PlayniteApi.Dialogs.SelectString("Enter the Steam app ID for $($game.Name). Find it in the game's Steam store URL.", 'Link achievements', [string](Get-AppId $game))
    if (!$answer.Result) { return }
    $value = $answer.SelectedString.Trim()
    if ($value -notmatch '^[1-9][0-9]{0,9}$') {
        $PlayniteApi.Dialogs.ShowMessage('Enter a positive numeric app ID.', 'Achievements')
        return
    }
    $file = Get-LinkPath $game
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
    [IO.File]::WriteAllText($file, $value)
    [LibraryAchievements.AchievementPanel]::RefreshLinkedGame([string]$game.Id)
}

function Read-CacheJson($path) {
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        return ,(Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
}

function Get-NameChecksum([string]$name) {
    [long]$crc = 4294967295
    foreach ($byte in [Text.Encoding]::UTF8.GetBytes($name)) {
        $crc = $crc -bxor $byte
        for ($i = 0; $i -lt 8; $i++) {
            if ($crc -band 1) { $crc = ($crc -shr 1) -bxor 3988292384 }
            else { $crc = $crc -shr 1 }
        }
    }
    return ($crc -bxor 4294967295)
}

function Get-WatcherGame($game, $id) {
    $root = Join-Path $env:APPDATA 'Achievement Watcher/steam_cache'
    $schemaRoot = Join-Path $root 'schema'
    if (!(Test-Path -LiteralPath $schemaRoot)) { return }
    $languages = Get-ChildItem -LiteralPath $schemaRoot -Directory | Sort-Object @{Expression={ $_.Name -eq 'english' };Descending=$true},Name
    if (!$languages) { return }
    if (!$id) {
        $apps = Read-CacheJson (Join-Path $schemaRoot 'appList.json')
        $found = @($apps | Where-Object { $_.name -eq $game.Name })
        if ($found.Count -ne 1) { return }
        $id = [string]$found[0].appid
        if ($id -notmatch '^[1-9][0-9]{0,9}$') { return }
    }

    foreach ($lang in $languages) {
        $schema = Read-CacheJson (Join-Path $lang.FullName "$id.db")
        if ($schema.achievement.list) { break }
    }
    if (!$schema.achievement.list) { return }
    $times = @{}
    $states = @{}
    $hasData = $false
    $steam = $game.PluginId -eq $script:steamPlugin
    if ($steam) {
        $active = (Get-ItemProperty 'HKCU:/Software/Valve/Steam/ActiveProcess' -ErrorAction SilentlyContinue).ActiveUser
        if ($active) { $cache = Read-CacheJson (Join-Path $root "user/$active/$id.db") }
    } else {
        $cache = Read-CacheJson (Join-Path $root "data/$id.db")
    }
    if ($null -ne $cache) {
        $hasData = $true
        foreach ($entry in $cache) {
            $key = if ($entry.apiname) { $entry.apiname } elseif ($entry.id) { $entry.id } else { $entry.name }
            if ($key) { $times[[string]$key] = [long]$entry.UnlockTime; $states[[string]$key] = ($entry.Achieved -eq 1 -or $entry.Unlocked -eq 1) }
        }
    }
    $binary = Join-Path $env:APPDATA "SmartSteamEmu/$id/stats.bin"
    $checksums = @{}
    if (!$steam -and (Test-Path -LiteralPath $binary)) {
        $bytes = [IO.File]::ReadAllBytes($binary)
        if ($bytes.Length -ge 4 -and ($bytes.Length - 4) -eq 24L * [BitConverter]::ToInt32($bytes,0)) {
            $hasData = $true
            for ($offset = 4; $offset -lt $bytes.Length; $offset += 24) {
                if ([BitConverter]::ToInt32($bytes,$offset+20) -eq 1) {
                    $checksums[[string][BitConverter]::ToUInt32($bytes,$offset)] = $true
                }
            }
        }
    }
    if (!$hasData -and $steam) { return }
    foreach ($row in $schema.achievement.list) {
        $unlocked = $states[[string]$row.name] -or ($checksums.Count -and $checksums[[string](Get-NameChecksum $row.name)])
        $row | Add-Member -Force NoteProperty UnlockTime ([long]$times[[string]$row.name])
        $row | Add-Member -Force NoteProperty Achieved ([bool]$unlocked)
    }
    return $schema
}
function Show-LibraryAchievements($eventArgs) {
    $game = $eventArgs.Games[0]
    try {
        $record = Sync-GameRecord $game
        if (!$record) {
            $PlayniteApi.Dialogs.ShowMessage("No achievement records found for $($game.Name). Link the Steam app ID if this game was added manually, or import a previous achievement backup from the main menu.", 'Achievements')
            return
        }
        $window = $PlayniteApi.Dialogs.CreateWindow((New-Object Playnite.SDK.WindowCreationOptions))
        $window.Title = "$($game.Name) - Achievements"
        $window.Height = 615
        $window.Width = 820
        $window.Content = [LibraryAchievements.AchievementPanel]::ForRecord($record)
        [void]$window.ShowDialog()
    } catch { $PlayniteApi.Dialogs.ShowMessage($_.Exception.Message, 'Achievements') }
}


function GetMainMenuItems($eventArgs) {
    foreach ($entry in @(@('Test achievement popup', 'Test-AchievementPopup'), @('Export achievements...', 'Export-Achievements'), @('Import achievements...', 'Import-Achievements'))) {
        $item = New-Object Playnite.SDK.Plugins.ScriptMainMenuItem
        $item.MenuSection = 'Achievements'
        $item.Description = $entry[0]
        $item.FunctionName = $entry[1]
        $item
    }
}

function Get-StorePath {
    Join-Path $PlayniteApi.Paths.ExtensionsDataPath 'LibraryAchievements_94e64071-d90d-4227-975a-967cccf5c311/history.json'
}

function Write-History($path,$games) {
    $json = ConvertTo-Json -InputObject @{version=1;games=@($games)} -Depth 10
    $dir = [IO.Path]::GetDirectoryName($path)
    [void][IO.Directory]::CreateDirectory($dir)
    $temp = Join-Path $dir ([guid]::NewGuid().ToString())
    try {
        [IO.File]::WriteAllText($temp,$json)
        if ([IO.File]::Exists($path)) { [IO.File]::Replace($temp,$path,([IO.Path]::ChangeExtension($temp,'bak'))); [IO.File]::Delete([IO.Path]::ChangeExtension($temp,'bak')) }
        else { [IO.File]::Move($temp,$path) }
    } finally { [IO.File]::Delete($temp) }
}

function Read-History($path) {
    if (!(Test-Path -LiteralPath $path)) { return }
    $data = Read-CacheJson $path
    if ($data.version -ne 1 -or $data.games -isnot [array]) { throw 'Invalid achievement backup.' }
    foreach ($entry in $data.games) {
        if (!$entry.id -or !$entry.title -or !$entry.rows) { throw 'Incomplete game record in achievement history.' }
        foreach ($row in $entry.rows) {
            if (!$row.name -or $row.Achieved -isnot [bool]) { throw 'Invalid achievement in backup.' }
        }
        $entry
    }
}

function Find-History($games,$identity) {
    foreach ($g in $games) { if ($g.id -eq $identity.id) { return $g } }
    $matchesByProvider = @($games | Where-Object { $_.plugin -eq $identity.plugin -and (($_.providerId -and $_.providerId -eq $identity.providerId) -or ($_.appId -and $_.appId -eq $identity.appId)) })
    if ($matchesByProvider.Count -eq 1) { return $matchesByProvider[0] }
    if ($identity.plugin -eq [guid]::Empty) {
        $byTitle = @($games | Where-Object { $_.plugin -eq $identity.plugin -and $_.title -eq $identity.title -and (!$identity.appId -or !$_.appId -or $_.appId -eq $identity.appId) })
        if ($byTitle.Count -eq 1) { return $byTitle[0] }
    }
}

function Merge-Rows($old,$new) {
    $rows = @{}
    foreach ($row in @($old) + @($new)) {
        if (!$row.name) { continue }
        $key = [string]$row.name
        $prev = $rows[$key]
        $time = [long]$row.UnlockTime
        if ($prev.UnlockTime -gt 0 -and ($time -le 0 -or $prev.UnlockTime -lt $time)) { $time = $prev.UnlockTime }
        $icon = if ($row.icon) { $row.icon } else { $prev.icon }
        $gray = if ($row.icongray) { $row.icongray } else { $prev.icongray }
        $rows[$key] = [pscustomobject]@{icon=$icon;icongray=$gray;name=$key;displayName=$row.displayName;description=$row.description;hidden=$row.hidden;Achieved=[bool]($prev.Achieved -or $row.Achieved);UnlockTime=$time}
    }
    $rows.Values
}

function Get-LocalUnlocks($id) {
    if ($id -notmatch '^[1-9][0-9]{0,9}$') { return }
    foreach ($folder in 'Goldberg SteamEmu Saves','GSE Saves') {
        $data = Read-CacheJson (Join-Path $env:APPDATA "$folder/$id/achievements.json")
        if (!$data) { continue }
        foreach ($prop in $data.psobject.Properties) {
            if ($null -eq $prop.Value.earned) { continue }
            [pscustomobject]@{name=$prop.Name;displayName=$prop.Name;Achieved=($prop.Value.earned -eq 1);UnlockTime=[long]$prop.Value.earned_time}
        }
    }
}

function Get-OnlineFixUnlocks($id, $catalog) {
    $file = Join-Path $env:PUBLIC "Documents/OnlineFix/$id/Stats/Achievements.ini"
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { return }
    $known = @{}
    foreach ($row in $catalog) { $known[$row.name] = $true }
    $entries = @{}
    $section = ''
    foreach ($line in Get-Content -LiteralPath $file) {
        if ($line -match '^\s*\[([^\]]+)\]') { $section = $Matches[1].Trim(); continue }
        if ($line -notmatch '^\s*([^;#=]+?)\s*=\s*(\d+|true|false)\s*$') { continue }
        $key = $Matches[1].Trim()
        $value = $Matches[2]
        if ($known.ContainsKey($section)) { $name = $section; $field = $key }
        elseif ($known.ContainsKey($key) -and $section -in 'Achievements','Achievement','') { $name = $key; $field = 'entry' }
        else { continue }
        if (!$entries.ContainsKey($name)) { $entries[$name] = @{name=$name;Achieved=$false;UnlockTime=0} }
        $entry = $entries[$name]
        switch -Regex ($field) {
            '^(Achieved|HaveAchieved|Unlocked|State|entry)$' {
                $entry.Achieved = $value -in '1','true'
                if ($field -eq 'entry' -and $value -match '^\d{9,10}$') {
                    $entry.Achieved = $true
                    $entry.UnlockTime = [long]$value
                }
            }
            '^(UnlockTime|TimeUnlocked|Timestamp|Time)$' { if ($value -match '^\d{1,10}$') { $entry.UnlockTime = [long]$value } }
        }
    }
    foreach ($entry in $entries.Values) { if ($entry.Achieved) { [pscustomobject]$entry } }
}

function Get-LinkedCatalog($game, $id) {
    if ($id -notmatch '^[1-9][0-9]{0,9}$') { return }
    if ($game.InstallDirectory) {
        $path = Join-Path $game.InstallDirectory 'steam_settings/achievements.json'
        $definitions = Read-CacheJson $path
        if ($definitions -is [array] -and $definitions[0].name) { $definitions; return }
    }
    $steamRoot = (Get-ItemProperty 'HKCU:/Software/Valve/Steam' -ErrorAction SilentlyContinue).SteamPath
    if (!$steamRoot) { $steamRoot = Join-Path ${env:ProgramFiles(x86)} 'Steam' }
    $rows = @(Read-SteamGameStats (Join-Path $steamRoot 'appcache/stats') '' $id -DefinitionsOnly)
    if ($rows.Count) { $rows; return }
    $bundled = Read-CacheJson (Join-Path $PSScriptRoot "Catalog/$id.json")
    if ($bundled) { $bundled; return }
    $folder = Join-Path (Split-Path (Get-StorePath)) 'Catalog'
    $file = Join-Path $folder "$id.json"
    $cached = Read-CacheJson $file
    if ($cached -and [IO.File]::GetLastWriteTimeUtc($file) -gt [datetime]::UtcNow.AddDays(-7)) { $cached; return }
    try {
        $url = "https://api.steampowered.com/IPlayerService/GetGameAchievements/v1/?appid=$id&language=english"
        $reply = Invoke-RestMethod -UseBasicParsing -Uri $url -TimeoutSec 6 -ErrorAction Stop
        $rows = @(foreach ($item in $reply.response.achievements) {
            if (!$item.internal_name -or $item.archived) { continue }
            [pscustomobject]@{name=$item.internal_name;displayName=$item.localized_name;description=$item.localized_desc;hidden=[int]$item.hidden;icon=$item.icon;icongray=$item.icon_gray}
        })
        if ($rows.Count) {
            $rows
            [void][IO.Directory]::CreateDirectory($folder)
            $temp = Join-Path $folder ([guid]::NewGuid().ToString())
            try {
                [IO.File]::WriteAllText($temp,(ConvertTo-Json -InputObject $rows -Depth 5))
                if ([IO.File]::Exists($file)) { [IO.File]::Replace($temp,$file,$null) }
                else { [IO.File]::Move($temp,$file) }
            } finally { [IO.File]::Delete($temp) }
            return
        }
    } catch { if ($rows.Count) { return } }
    if ($cached) { $cached }
}

function Get-SteamUnlocks($id) {
    if ($id -notmatch '^[1-9][0-9]{0,9}$') { return }
    $active = (Get-ItemProperty 'HKCU:/Software/Valve/Steam/ActiveProcess' -ErrorAction SilentlyContinue).ActiveUser
    if (!$active) { return }
    $profile = 76561197960265728L + [uint32]$active
    try {
        $reply = Invoke-WebRequest -UseBasicParsing -Uri "https://steamcommunity.com/profiles/$profile/stats/$id/?xml=1" -TimeoutSec 5 -ErrorAction Stop
        $xml = New-Object System.Xml.XmlDocument
        $xml.XmlResolver = $null
        $xml.LoadXml($reply.Content)
        foreach ($entry in $xml.SelectNodes('/playerstats/achievements/achievement')) {
            $name = $entry.SelectSingleNode('apiname').InnerText
            if (!$name) { continue }
            [pscustomobject]@{name=$name;displayName=$entry.SelectSingleNode('name').InnerText;description=$entry.SelectSingleNode('description').InnerText;icon=[string]$entry.iconClosed;icongray=[string]$entry.iconOpen;Achieved=($entry.GetAttribute('closed') -eq '1');UnlockTime=[long]$entry.unlockTimestamp}
        }
    } catch { return }
}
function Sync-GameRecord($game, [switch]$ReadOnly) {
    $path = Get-StorePath
    $games = @(Read-History $path)
    $identity = [pscustomobject]@{id=[string]$game.Id;title=$game.Name;plugin=[string]$game.PluginId;providerId=[string]$game.GameId;appId=(Get-AppId $game);rows=@()}
    $previous = Find-History $games $identity
    $replaced = $previous
    if ($identity.appId -and $previous.appId -and $identity.appId -ne $previous.appId) { $previous = $null }
    if (!$identity.appId -and $previous.appId) { $identity.appId = $previous.appId }
    try {
        $local = if ($game.PluginId -ne $script:steamPlugin) { Get-LocalUnlocks $identity.appId }
        $watcher = Get-WatcherGame $game $identity.appId
        if ($game.PluginId -eq $script:steamPlugin) { $local = @(Get-SteamCacheRows $identity.appId)
            if (!$local.Count) { $local = @(Get-SteamUnlocks $identity.appId) } }
        $catalog = @($watcher.achievement.list | Where-Object { $_.name })
        if ($game.PluginId -ne $script:steamPlugin -and $identity.appId) {
            if (!$catalog.Count) { $catalog = @(Get-LinkedCatalog $game $identity.appId) }
            $online = @(Get-OnlineFixUnlocks $identity.appId $catalog)
            $local = @($local) + $online
        }
        $fresh = @(Merge-Rows $local $catalog)
    } catch {
        if ($previous) { return $previous }
        throw
    }
    if (!$fresh.Count) { return $previous }
    $identity.rows = @(Merge-Rows $previous.rows $fresh)
    if (!$ReadOnly) { Write-History $path (@($games | Where-Object { $_ -ne $replaced }) + $identity) }
    return $identity
}

function Test-AchievementPopup {
    [LibraryAchievements.UnlockNotifications]::Show('Playnite','Test notification')
}

function OnGameStarted($eventArgs) {
    $game = $eventArgs.Game
    if ($game.PluginId -eq $script:steamPlugin) { return }
    $id = Get-AppId $game
    if (!$id) { return }
    $files = @(
        (Join-Path $env:PUBLIC "Documents/OnlineFix/$id/Stats/Achievements.ini"),
        (Join-Path $env:APPDATA "GSE Saves/$id/achievements.json"),
        (Join-Path $env:APPDATA "Goldberg SteamEmu Saves/$id/achievements.json"),
        (Join-Path $env:APPDATA "SmartSteamEmu/$id/stats.bin"),
        (Join-Path $env:APPDATA "Achievement Watcher/steam_cache/data/$id.db")
    )
    [LibraryAchievements.UnlockNotifications]::Start([string]$game.Id,$game.Name,$PSCommandPath,$PlayniteApi,$game,$files)
}

function OnGameStopped($eventArgs) {
    [LibraryAchievements.UnlockNotifications]::Stop([string]$eventArgs.Game.Id)
    try { [void](Sync-GameRecord $eventArgs.Game) } catch { $__logger.Warn("Achievement sync failed: $_") }
    [LibraryAchievements.AchievementPanel]::RefreshLinkedGame([string]$eventArgs.Game.Id)
}

function Export-Achievements {
    try {
        $games = @(Read-History (Get-StorePath))
        if (!$games.Count) { $PlayniteApi.Dialogs.ShowMessage('No achievements have been saved yet.', 'Achievements'); return }
        $path = $PlayniteApi.Dialogs.SaveFile('Achievement backup|*.json')
        if ($path) { Write-History $path $games }
    } catch { $PlayniteApi.Dialogs.ShowMessage($_.Exception.Message,'Achievements') }
}

function Import-Achievements {
    try {
        $path = $PlayniteApi.Dialogs.SelectFile('Achievement backup|*.json')
        if (!$path) { return }
        $incoming = @(Read-History $path)
        $store = Get-StorePath
        $games = @(Read-History $store)
        foreach ($game in $incoming) {
            $existing = Find-History $games $game
            if ($existing) { $existing.rows = @(Merge-Rows $existing.rows $game.rows) }
            else { $games += $game }
        }
        Write-History $store $games
        $PlayniteApi.Dialogs.ShowMessage("Imported achievement history for $($incoming.Count) games.", 'Achievements')
    } catch { $PlayniteApi.Dialogs.ShowMessage($_.Exception.Message,'Achievements') }
}

function Get-SteamCacheRows($id) {
    $steam = Get-ItemProperty 'HKCU:/Software/Valve/Steam' -ErrorAction SilentlyContinue
    $root = $steam.SteamPath
    if (!$root) { $root = Join-Path ${env:ProgramFiles(x86)} 'Steam' }
    $active = (Get-ItemProperty 'HKCU:/Software/Valve/Steam/ActiveProcess' -ErrorAction SilentlyContinue).ActiveUser
    if (!$active) {
        $usersPath = Join-Path $root 'config/loginusers.vdf'
        if (Test-Path -LiteralPath $usersPath) {
            $users = Get-Content -Raw -LiteralPath $usersPath
            foreach ($entry in [regex]::Matches($users, '"(\d{17})"\s*\{([^}]+)\}')) {
                $account = [regex]::Match($entry.Groups[2].Value, '(?i)"AccountName"\s*"([^"]+)"')
                if (($steam.AutoLoginUser -and $account.Groups[1].Value -eq $steam.AutoLoginUser) -or (!$steam.AutoLoginUser -and $entry.Groups[2].Value -match '(?i)"AutoLogin"\s*"1"')) {
                    $active = [long]$entry.Groups[1].Value - 76561197960265728L
                    break
                }
            }
        }
    }
    if (!$active) { return }
    Read-SteamGameStats (Join-Path $root 'appcache/stats') $active $id
}

function Read-SteamGameStats($folder,$account,$id,[switch]$DefinitionsOnly) {
    $schemaPath = Join-Path $folder "UserGameStatsSchema_$id.bin"
    $statePath = Join-Path $folder "UserGameStats_${account}_$id.bin"
    if (!(Test-Path -LiteralPath $schemaPath) -or (!$DefinitionsOnly -and !(Test-Path -LiteralPath $statePath))) { return }
    try {
        $schema = [LibraryAchievements.SteamCache]::Read($schemaPath)[$id].stats
        $states = @{}
        if (!$DefinitionsOnly) { $states = [LibraryAchievements.SteamCache]::Read($statePath).cache }
    } catch { return }
    foreach ($group in $schema.Keys) {
        $bits = $schema[$group].bits
        foreach ($bit in $bits.Keys) {
            if ($bit -notmatch '^\d+$' -or [int]$bit -gt 31) { continue }
            $row = $bits[$bit]
            $state = $states[$group]
            $time = if ($state.AchievementTimes) { $state.AchievementTimes[$bit] }
            $name = $row.display.name.english
            if (!$name) { $name = $row.name }
            [pscustomobject]@{name=$row.name;displayName=$name;description=$row.display.desc.english;hidden=$row.display.hidden;icon=$row.display.icon;icongray=$row.display.icon_gray;Achieved=[bool]([long]$state.data -band (1L -shl [int]$bit));UnlockTime=[long]$time}
        }
    }
}

function OnApplicationStarted {
    $overview = 'Playnite.DesktopApp.Controls.Views.GameOverview' -as [type]
    if ($overview) {
        [LibraryAchievements.AchievementPanel]::Install($overview, $PSCommandPath, $PlayniteApi)
    }
    $statistics = 'Playnite.DesktopApp.Controls.LibraryStatistics' -as [type]
    if ($statistics) {
        [LibraryAchievements.AchievementPanel]::InstallStatistics($statistics, $PSCommandPath, $PlayniteApi)
    }
}


