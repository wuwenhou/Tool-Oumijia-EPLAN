# Probe the SQLite provider that EPLAN's host runtime ships in its Bin folder.
# Read-only: loads the existing assembly, opens a temp DB, reports capabilities, deletes the temp DB.
# This is NOT the Tool provider: the Tool source has no SQLite reference.
$ErrorActionPreference = 'Continue'
$bin = 'C:\Program Files\EPLAN\Platform\2022.0.3\Bin'
$tmp = Join-Path $env:TEMP ('oumijia-host-probe-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
try {
    $asm = [Reflection.Assembly]::LoadFrom((Join-Path $bin 'System.Data.SQLite.dll'))
    Write-Output "assembly=$($asm.FullName)"
    $conn = New-Object System.Data.SQLite.SQLiteConnection("Data Source=$tmp\probe.sqlite3;Version=3;")
    $conn.Open()
    $cmd = $conn.CreateCommand()
    $cmd.CommandText = 'select sqlite_version()'
    Write-Output "sqlite_version=$($cmd.ExecuteScalar())"
    $cmd.CommandText = 'pragma compile_options'
    $reader = $cmd.ExecuteReader()
    $opts = @()
    while ($reader.Read()) { $opts += $reader.GetString(0) }
    $reader.Close()
    Write-Output "compile_options=$($opts -join ';')"
    $hasFts5 = ($opts -contains 'ENABLE_FTS5')
    Write-Output "has_fts5=$hasFts5"
    try {
        $cmd.CommandText = "CREATE VIRTUAL TABLE probe_fts USING fts5(text)"
        $cmd.ExecuteNonQuery() | Out-Null
        Write-Output 'fts5_create=OK'
    } catch {
        Write-Output "fts5_create=EXCEPTION $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    }
    try {
        $cmd.CommandText = "CREATE VIRTUAL TABLE probe_tri USING fts5(text, tokenize='trigram case_sensitive 0')"
        $cmd.ExecuteNonQuery() | Out-Null
        Write-Output 'trigram_create=OK'
    } catch {
        Write-Output "trigram_create=EXCEPTION $($_.Exception.GetType().FullName): $($_.Exception.Message)"
    }
    $conn.Close()
} catch {
    Write-Output "PROBE_EXCEPTION=$($_.Exception.GetType().FullName): $($_.Exception.Message)"
} finally {
    try { [System.Data.SQLite.SQLiteConnection]::ClearAllPools() } catch { }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
