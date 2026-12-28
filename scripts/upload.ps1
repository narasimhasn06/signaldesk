# SignalDesk: sends finished video projects from this computer to the Uploads page.
#
#   powershell -ExecutionPolicy Bypass -File .\scripts\upload.ps1 "D:\videos\Sweden-February-30"
#   powershell -ExecutionPolicy Bypass -File .\scripts\upload.ps1 "D:\videos\One" "D:\videos\Two" -Workspace narasimha-sn
#
#   -Workspace   the workspace's name or short name (default: yesteroops)
#   -Check       only shows which files it would send; nothing leaves the computer
#   -Force       adds the video even when SignalDesk already has one with this name and size
#
# It takes the finished MP4, the thumbnail and the text file (upload_pack.md), as the Uploads page does with a dropped
# folder. It only adds the card: you still check and approve it in SignalDesk, and nothing is published from here.
# The first run asks for your SignalDesk email and password. The password is never stored. The sign-in it gives (8 hours)
# is kept in .local\upload-session.json (git-ignored), encrypted for your Windows account.

param(
    [Parameter(Mandatory = $true, Position = 0, ValueFromRemainingArguments = $true)][string[]]$Folder,
    [string]$Workspace = 'yesteroops',
    [string]$Api = 'https://api.signaldesk.narasimhasn.com',
    [switch]$Check,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path -Parent $PSScriptRoot
$sessionFile = Join-Path $root (Join-Path '.local' 'upload-session.json')
$utf8 = New-Object Text.UTF8Encoding $false
$curl = (Get-Command 'curl.exe', 'curl' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
$script:token = $null

function Get-Problem($failure) {
    # The API explains a refusal in "detail". Windows PowerShell 5.1 and PowerShell 7 keep the answer in different places.
    $text = "$($failure.ErrorDetails.Message)"
    if (-not $text -and $failure.Exception.Response -is [Net.HttpWebResponse]) {
        try { $text = (New-Object IO.StreamReader($failure.Exception.Response.GetResponseStream(), $utf8)).ReadToEnd() } catch { $text = '' }
    }
    try { $detail = ($text | ConvertFrom-Json).detail } catch { $detail = $null }
    if ($detail) { return $detail }
    return $failure.Exception.Message
}

function Invoke-Api([string]$method, [string]$path, $body = $null) {
    $call = @{ Method = $method; Uri = "$Api$path"; TimeoutSec = 120; UseBasicParsing = $true; Headers = @{} }
    if ($script:token) { $call.Headers.Authorization = "Bearer $($script:token)" }
    if ($null -ne $body) {
        $call.Body = $utf8.GetBytes((ConvertTo-Json -InputObject $body -Depth 6 -Compress))
        $call.ContentType = 'application/json; charset=utf-8'
    }
    # The bytes are read as UTF-8 here, because Windows PowerShell 5.1 can guess wrong and spoil emoji and rupee signs.
    $answer = Invoke-WebRequest @call
    $bytes = $answer.RawContentStream.ToArray()
    if ($bytes.Length -eq 0) { return $null }
    return ($utf8.GetString($bytes) | ConvertFrom-Json)
}

function Connect-SignalDesk {
    if (Test-Path -LiteralPath $sessionFile) {
        try {
            $saved = [IO.File]::ReadAllText($sessionFile) | ConvertFrom-Json
            if ($saved.api -eq $Api -and [long]$saved.until -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 1800) {
                $secret = ConvertTo-SecureString $saved.token
                $script:token = (New-Object Management.Automation.PSCredential('x', $secret)).GetNetworkCredential().Password
                return Invoke-Api 'GET' '/api/me'
            }
        } catch { $script:token = $null }
    }
    $who = Get-Credential -Message 'Your SignalDesk email and password'
    if (-not $who) { throw 'No sign-in given.' }
    try { $in = Invoke-Api 'POST' '/api/auth/login' @{ email = $who.UserName; password = $who.GetNetworkCredential().Password } }
    catch { throw "Sign-in failed: $(Get-Problem $_)" }
    $script:token = $in.accessToken
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $sessionFile) | Out-Null
    $kept = @{ api = $Api; until = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + $in.expiresIn; token = (ConvertTo-SecureString $in.accessToken -AsPlainText -Force | ConvertFrom-SecureString) }
    [IO.File]::WriteAllText($sessionFile, ($kept | ConvertTo-Json), $utf8)
    return Invoke-Api 'GET' '/api/me'
}

function Find-Project([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "There is no folder $path" }
    $files = @(Get-ChildItem -LiteralPath $path -File)
    $texts = @($files | Where-Object { $_.Extension -in '.md', '.txt' })
    $text = @($texts | Where-Object { $_.Name -match 'pack|upload' }) + $texts | Select-Object -First 1
    $words = if ($text) { [IO.File]::ReadAllText($text.FullName, $utf8) } else { '' }
    # Working clips are left out: the finished video is the one the text file names, or else the largest.
    $videos = @($files | Where-Object { $_.Extension -in '.mp4', '.mov', '.m4v' } | Sort-Object Length -Descending)
    $finished = @($videos | Where-Object { $_.Name -notmatch '(_reel|_16x9|_1x1|video_only|preview|lipsync|[-_]base|^seg\d|[-_]raw)' })
    if ($finished.Count -eq 0) { $finished = $videos }
    $video = @($finished | Where-Object { $words.Contains($_.Name) }) + $finished | Select-Object -First 1
    if (-not $video) { throw "No MP4 or MOV video in $path" }
    $picture = $files | Where-Object { $_.Extension -in '.jpg', '.jpeg', '.png' -and $_.Name -match 'thumb|cover' -and $_.Name -notmatch 'clean|sheet' } |
        Sort-Object @{ Expression = { if ($_.Name -match 'thumb') { 0 } else { 1 } } }, Name | Select-Object -First 1
    return @{ Video = $video; Picture = $picture; Text = $text; Words = $words }
}

function Send-File([string]$url, [string]$file, [string]$type) {
    # The address is signed for this one file and content type. It is handed over in a file, so it never shows in the list of running programs.
    $list = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::WriteAllText($list, "url = `"$url`"`nheader = `"Content-Type: $type`"`n", $utf8)
        & $curl --config $list --upload-file $file --fail --progress-bar --retry 3 --connect-timeout 30 --output ([IO.Path]::Combine([IO.Path]::GetTempPath(), 'signaldesk-upload.out'))
        if ($LASTEXITCODE -ne 0) { throw "The storage did not take $(Split-Path -Leaf $file) (curl code $LASTEXITCODE)." }
    } finally { Remove-Item -LiteralPath $list -Force -ErrorAction SilentlyContinue }
}

function Get-Jpeg($picture) {
    # YouTube and Instagram both take a JPEG under 2 MB.
    if ($picture.Extension -in '.jpg', '.jpeg' -and $picture.Length -le 2MB) { return @{ Path = $picture.FullName; Made = $false } }
    Add-Type -AssemblyName System.Drawing
    $out = [IO.Path]::Combine([IO.Path]::GetTempPath(), "signaldesk-$([Guid]::NewGuid().ToString('N')).jpg")
    $image = [Drawing.Image]::FromFile($picture.FullName)
    try {
        $scale = [Math]::Min(1.0, 1920.0 / [Math]::Max($image.Width, $image.Height))
        $small = New-Object Drawing.Bitmap ([int]($image.Width * $scale)), ([int]($image.Height * $scale))
        $g = [Drawing.Graphics]::FromImage($small)
        $g.Clear([Drawing.Color]::White)
        $g.InterpolationMode = 'HighQualityBicubic'
        $g.DrawImage($image, 0, 0, $small.Width, $small.Height)
        $g.Dispose()
        $jpeg = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
        foreach ($quality in 92, 80, 65) {
            $with = New-Object Drawing.Imaging.EncoderParameters 1
            $with.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), ([long]$quality)
            $small.Save($out, $jpeg, $with)
            if ((Get-Item -LiteralPath $out).Length -le 2MB) { break }
        }
        $small.Dispose()
    } finally { $image.Dispose() }
    return @{ Path = $out; Made = $true }
}

function Get-PlainName([string]$name) { return ($name.ToLowerInvariant() -replace '[^\p{L}\p{N}]+', ' ').Trim() }

function Send-Project($project, [string]$base) {
    $video = $project.Video
    $known = @((Invoke-Api 'GET' $base).uploads | Where-Object { $_.fileName -eq $video.Name -and $_.bytes -eq $video.Length })
    if ($known.Count -gt 0 -and -not $Force) {
        Write-Host "  SKIPPED: SignalDesk already has $($video.Name) with this size. Add -Force to send it again." -ForegroundColor Yellow
        return $false
    }
    $made = Invoke-Api 'POST' $base @{ fileName = $video.Name; bytes = $video.Length }
    $id = $made.upload.id
    $done = $false
    try {
        $notes = @()
        if ($project.Text) {
            $t = Invoke-Api 'POST' "$base/read-text" @{ text = $project.Words }
            $u = $made.upload
            $f = [ordered]@{}
            foreach ($name in 'title', 'description', 'tags', 'playlistId', 'playlistTitle', 'categoryId', 'madeForKids', 'privacy', 'aiContent', 'toYouTube', 'toInstagram', 'caption', 'shareToFeed', 'pinnedComment') { $f[$name] = $u.$name }
            $limits = @{ title = 100; caption = 2200; pinnedComment = 500 }
            foreach ($name in 'title', 'description', 'caption', 'pinnedComment') {
                $value = $t.$name
                if (-not $value) { continue }
                if ($limits[$name] -and $value.Length -gt $limits[$name]) {
                    $value = $value.Substring(0, $limits[$name]).TrimEnd()
                    $notes += "The $name was too long and is shortened: check it."
                }
                $f[$name] = $value
            }
            $f.tags = [object[]]@($(if ($t.tags) { $t.tags } else { $f.tags }) | Where-Object { $_ })
            if ($t.playlist -and @($u.channels | Where-Object { $_.channel -eq 'youtube' -and $_.account }).Count -gt 0) {
                try {
                    $wanted = "$(Get-PlainName $t.playlist) "
                    $lists = (Invoke-Api 'GET' ($base -replace '/uploads$', '/channels/youtube/playlists')).playlists
                    $list = $lists | Where-Object { (Get-PlainName $_.title) -and $wanted.StartsWith("$(Get-PlainName $_.title) ", [StringComparison]::Ordinal) } | Sort-Object { $_.title.Length } -Descending | Select-Object -First 1
                    $f.playlistId = $list.id
                    $f.playlistTitle = $list.title
                    if (-not $list) { $notes += "Your channel has no playlist called '$($t.playlist)': choose one on the card." }
                } catch { $notes += "The playlists could not be read: check the playlist on the card." }
            }
            Invoke-Api 'PUT' "$base/$id" $f | Out-Null
            foreach ($name in 'title', 'description', 'caption') { if (-not $t.$name) { $notes += "Not found in $($project.Text.Name): $name." } }
        } else { $notes += 'No text file in the folder: fill in the card by hand.' }

        if ($project.Picture) {
            $jpeg = Get-Jpeg $project.Picture
            try {
                $to = Invoke-Api 'POST' "$base/$id/thumbnail"
                Send-File $to.uploadUrl $jpeg.Path 'image/jpeg'
                Invoke-Api 'POST' "$base/$id/thumbnail/arrived" @{ key = $to.key } | Out-Null
            } finally { if ($jpeg.Made) { Remove-Item -LiteralPath $jpeg.Path -Force -ErrorAction SilentlyContinue } }
        } else { $notes += 'No thumbnail in the folder: add one on the card.' }

        Send-File $made.uploadUrl $video.FullName $made.contentType
        $r = Invoke-Api 'POST' "$base/$id/arrived"
        $done = $true
        Write-Host "  ADDED: $($r.upload.title)" -ForegroundColor Green
        if ($r.upload.playlistTitle) { Write-Host "  Playlist: $($r.upload.playlistTitle)" }
        foreach ($n in $notes) { Write-Host "  Check: $n" -ForegroundColor Yellow }
        return $true
    } finally {
        # A card without its video is of no use: take it away again.
        if (-not $done) { try { Invoke-Api 'DELETE' "$base/$id" | Out-Null } catch { Write-Host '  An empty card may be left on the Uploads page: remove it there.' -ForegroundColor Yellow } }
    }
}

$failed = 0
$added = 0
try {
    if (-not $curl) { throw 'curl.exe was not found (it is part of Windows 10 and 11).' }
    try { [Console]::OutputEncoding = $utf8 } catch { }
    $base = $null
    if (-not $Check) {
        $me = Connect-SignalDesk
        $space = $me.workspaces | Where-Object { $_.slug -eq $Workspace -or $_.name -eq $Workspace } | Select-Object -First 1
        if (-not $space) { throw "No workspace called '$Workspace'. Yours: $(($me.workspaces | ForEach-Object { $_.slug }) -join ', ')" }
        $base = "/api/workspaces/$($space.slug)/uploads"
        Write-Host "Workspace: $($space.name)" -ForegroundColor Cyan
    }
    foreach ($path in $Folder) {
        $path = $path.Trim().Trim('"').TrimEnd('\')
        Write-Host ''
        Write-Host ">>> $path" -ForegroundColor Cyan
        try {
            $project = Find-Project $path
            Write-Host ("  Video:     {0} ({1:N0} MB)" -f $project.Video.Name, ($project.Video.Length / 1MB))
            Write-Host "  Thumbnail: $(if ($project.Picture) { $project.Picture.Name } else { 'none' })"
            Write-Host "  Text:      $(if ($project.Text) { $project.Text.Name } else { 'none' })"
            if (-not $Check -and (Send-Project $project $base)) { $added++ }
        } catch {
            $failed++
            Write-Host "  FAILED: $(Get-Problem $_)" -ForegroundColor Red
        }
    }
} catch {
    Write-Host "FAILED: $(Get-Problem $_)" -ForegroundColor Red
    exit 1
}
Write-Host ''
if ($Check) { Write-Host 'Only checked: nothing was sent.' }
elseif ($added -gt 0) { Write-Host 'Next: open SignalDesk > Uploads, check the card and approve it.' -ForegroundColor Cyan }
if ($failed -gt 0) { exit 1 }
