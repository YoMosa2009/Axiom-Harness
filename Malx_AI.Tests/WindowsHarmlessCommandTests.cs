using System;
using System.IO;
using Malx_AI.Agent;
using Xunit;

namespace Malx_AI.Tests
{
    /// <summary>
    /// Longer commands as models write them, none of which leaves the project: they must run without a question.
    /// Nothing here is executed; only the text is checked.
    /// </summary>
    public sealed class WindowsHarmlessCommandTests : IDisposable
    {
        private readonly string _base = Path.Combine(Path.GetTempPath(), "axiom-harmless-" + Guid.NewGuid().ToString("N"));
        private readonly string _root;

        public WindowsHarmlessCommandTests()
        {
            _root = Directory.CreateDirectory(Path.Combine(_base, "My Project")).FullName;
            Directory.CreateDirectory(Path.Combine(_root, "src", "deep"));
        }

        public void Dispose()
        {
            try { Directory.Delete(_base, recursive: true); } catch { }
        }

        [Theory]
        [InlineData(@"dotnet build -v q 2>&1 | Select-String -Pattern 'error|Warn' | Select-Object -First 40")]
        [InlineData(@"dotnet test --no-build --logger 'console;verbosity=normal' 2>&1 | Tee-Object -FilePath test.log | Select-Object -Last 50")]
        [InlineData(@"$p = Get-ChildItem -Recurse -Filter *.csproj; foreach ($x in $p) { dotnet build $x.FullName -c Release }")]
        [InlineData(@"dotnet ef migrations add Init --project src/App --startup-project src/App")]
        [InlineData(@"dotnet list package --outdated | Out-File outdated.txt")]
        [InlineData(@"dotnet format --verify-no-changes; if (-not $?) { dotnet format }")]
        [InlineData(@"$out = dotnet build 2>&1; $out | Where-Object { $_ -match 'error CS\d+' } | Sort-Object -Unique")]
        [InlineData(@"npm run lint -- --ext .ts,.tsx src")]
        [InlineData(@"npm ls --depth=0; npm outdated")]
        [InlineData(@"npm pkg set scripts.build=""vite build""")]
        [InlineData(@"npm create vite@latest web -- --template react-ts")]
        [InlineData(@"npm install react react-dom @types/react --save-dev")]
        [InlineData(@"npx tsc -p tsconfig.json --noEmit --pretty false 2>&1 | Select-Object -First 60")]
        [InlineData(@"npx vitest run src/a.test.ts --reporter=verbose")]
        [InlineData(@"npx playwright test --grep ""login works""")]
        [InlineData(@"cd src; npm ci; if ($LASTEXITCODE -eq 0) { npm run build }; cd ..")]
        [InlineData(@"$env:CI = 'true'; $env:NODE_OPTIONS = '--max-old-space-size=4096'; npm test")]
        [InlineData(@"yarn workspace web build; pnpm -r test")]
        [InlineData(@"python -m pip install -r requirements.txt --quiet --disable-pip-version-check")]
        [InlineData(@"python -m unittest discover -s tests -p 'test_*.py' -v")]
        [InlineData(@"python -c ""import json,sys; d=json.load(open('a.json')); print(len(d), sorted(d)[:5])""")]
        [InlineData(@"python -c ""import ast,sys; ast.parse(open('app.py', encoding='utf-8').read()); print('ok')""")]
        [InlineData(@"python -c ""import os; [print(os.path.join(r,f)) for r,_,fs in os.walk('src') for f in fs if f.endswith('.py')]""")]
        [InlineData(@"python -c ""import os; print(os.path.dirname('src/a/b.py'))""")]
        [InlineData(@"python -c ""from pathlib import Path; print(sum(1 for _ in Path('src').rglob('*.py')))""")]
        [InlineData(@"python -c ""from pathlib import Path; p = Path('src/a.txt'); print(p.parent.name, p.stem)""")]
        [InlineData(@"python -c ""import numpy as np; print(np.arange(6).reshape(2,3) / 2)""")]
        [InlineData(@"python -c ""print('a/b'.split('/'), 10//3, chr(65))""")]
        [InlineData(@"python -c ""import re; print(re.findall(r'\d+/\d+', '1/2 3/4'))""")]
        [InlineData(@"python manage.py makemigrations; python manage.py migrate --noinput")]
        [InlineData(@"uvicorn app.main:app --host 127.0.0.1 --port 8000")]
        [InlineData(@"python -m black . --check; python -m ruff check . --fix; python -m mypy src")]
        [InlineData(@"node -e ""const fs=require('fs'); fs.readdirSync('src').forEach(f=>console.log(f, fs.statSync('src/'+f).size))""")]
        [InlineData(@"node -e ""console.log(require('path').join('src','a.js'))""")]
        [InlineData(@"node -e ""const {execSync}=require('child_process'); console.log(execSync('git status').toString())""")]
        [InlineData(@"git log --since='2 weeks ago' --pretty=format:'%h %an: %s' --stat -- src/App")]
        [InlineData(@"git add src/a.cs src/b.cs; git commit -m 'Use ../shared instead of C:\old\path'")]
        [InlineData("git commit -m @'\nFix the path C:\\Users\\name in the docs\n\n- see ../README\n'@")]
        [InlineData(@"git diff --name-only HEAD~1 | ForEach-Object { Write-Output ""changed: $_"" }")]
        [InlineData(@"git diff --name-only | Where-Object { $_ -like '*.cs' } | Measure-Object")]
        [InlineData(@"git stash list; git branch -a --sort=-committerdate | Select-Object -First 10")]
        [InlineData(@"git log -1 --format=%H | Set-Content version.txt")]
        [InlineData(@"$sha = git rev-parse --short HEAD; Write-Output ""build $sha""")]
        [InlineData(@"$branch = (git branch --show-current).Trim(); git push -u origin $branch")]
        [InlineData(@"git checkout HEAD~2 -- src/a.cs; git restore --staged .")]
        [InlineData(@"git grep -n 'TODO' -- '*.cs' ':!bin'")]
        [InlineData(@"git config --get remote.origin.url")]
        [InlineData(@"git config --local user.name 'A B'")]
        [InlineData(@"git blame -L 10,20 src/a.cs")]
        [InlineData(@"cd src\deep; cat ..\a.txt")]
        [InlineData(@"cd src/deep; npm test; cd ../..; dir")]
        [InlineData(@"Push-Location src\deep; Get-ChildItem ..; Pop-Location; dir")]
        [InlineData(@"Set-Content src/a.js ""import x from '../lib/x.js'; export default x""")]
        [InlineData("Set-Content -Path src\\a.ts -Value @'\nimport { x } from '../../lib/x';\nconst p = 'C:\\\\Temp\\\\x';\n'@")]
        [InlineData("@'\n#include \"../a.h\"\nint main() { return 0; }\n'@ | Set-Content src\\main.c")]
        [InlineData("@'\nimport os\nprint(os.getcwd())\n'@ | Out-File -Encoding utf8 t.py; python t.py")]
        [InlineData(@"$c = Get-Content src\a.js -Raw; $c = $c -replace '\.\./old', '../new'; Set-Content src\a.js $c")]
        [InlineData(@"(Get-Content a.txt) | ForEach-Object { $_ -replace 'foo','bar' } | Set-Content a.txt")]
        [InlineData(@"Add-Content README.md ""`n## Install`n`nSee ../docs""")]
        [InlineData(@"[IO.File]::WriteAllText(""$PWD\a.txt"", ""C:\Users\you\y"")")]
        [InlineData(@"Write-Host 'Look in C:\Program Files\nodejs or ..\bin'")]
        [InlineData(@"$names = 'a','b','c'; foreach ($n in $names) { $f = ""src\$n.txt""; if (-not (Test-Path $f)) { New-Item $f -ItemType File } }")]
        [InlineData(@"$n = 0; while ($n -lt 3) { $n++; New-Item -ItemType Directory -Force ""out\run$n"" | Out-Null }")]
        [InlineData(@"$dirs = @('src','tests','docs'); $dirs | ForEach-Object { New-Item -ItemType Directory -Path $_ -Force }")]
        [InlineData(@"$map = @{ 'a.txt' = 'one'; 'b.txt' = 'two' }; foreach ($k in $map.Keys) { Set-Content -Path $k -Value $map[$k] }")]
        [InlineData(@"$map = @{ a = 'src\a.txt'; b = 'src\b.txt' }; $map.GetEnumerator() | ForEach-Object { Get-Content $_.Value }")]
        [InlineData(@"$files = Get-ChildItem src -Recurse -File; $files | Group-Object Extension | Sort-Object Count -Descending | Format-Table Name, Count")]
        [InlineData(@"Get-ChildItem src -Recurse -File | ForEach-Object { $r = $_.FullName; $l = (Get-Content $r | Measure-Object -Line).Lines; ""$l $r"" }")]
        [InlineData(@"Get-ChildItem *.png | ForEach-Object { $new = $_.Name -replace ' ', '_'; Rename-Item $_.FullName $new }")]
        [InlineData(@"Get-ChildItem *.jpg | ForEach-Object { ffmpeg -i $_.FullName ""out\$($_.BaseName).png"" }")]
        [InlineData(@"$latest = Get-ChildItem logs\*.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1; Get-Content $latest.FullName -Tail 20")]
        [InlineData(@"$latest = (Get-ChildItem dist -Filter *.zip | Sort-Object LastWriteTime)[-1]; Copy-Item $latest.FullName release.zip")]
        [InlineData(@"$total = 0; Get-ChildItem -Recurse -File | ForEach-Object { $total += $_.Length }; ""{0:N2} MB"" -f ($total / 1MB)")]
        [InlineData(@"$root = (Get-Location).Path; Get-ChildItem -Recurse -File | ForEach-Object { $_.FullName.Substring($root.Length + 1) }")]
        [InlineData(@"$root = $PWD.Path; $out = Join-Path $root 'dist'; if (Test-Path $out) { Remove-Item $out -Recurse -Force }; New-Item -ItemType Directory $out")]
        [InlineData(@"$src = Join-Path $PWD 'src'; $dst = Join-Path $PWD 'backup'; Copy-Item $src $dst -Recurse -Force")]
        [InlineData(@"$here = Split-Path -Leaf (Get-Location); Write-Output $here")]
        [InlineData(@"Get-ChildItem -Recurse -Directory -Filter node_modules | ForEach-Object { Remove-Item $_.FullName -Recurse -Force }")]
        [InlineData(@"Get-ChildItem -Recurse -Include bin,obj -Directory | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue")]
        [InlineData(@"'bin','obj' | ForEach-Object { if (Test-Path $_) { Remove-Item $_ -Recurse -Force } }")]
        [InlineData(@"Compare-Object (Get-Content a.txt) (Get-Content b.txt) | Format-Table -AutoSize")]
        [InlineData(@"$a = Get-FileHash a.zip; $b = Get-FileHash b.zip; if ($a.Hash -eq $b.Hash) { 'same' } else { 'different' }")]
        [InlineData(@"$json = Get-Content package.json | ConvertFrom-Json; $json.dependencies.PSObject.Properties | ForEach-Object { ""$($_.Name) $($_.Value)"" }")]
        [InlineData(@"Import-Csv data.csv | Where-Object { [int]$_.Age -gt 30 } | Export-Csv out.csv -NoTypeInformation")]
        [InlineData(@"Import-Csv data.csv | Group-Object City | ForEach-Object { [pscustomobject]@{ City = $_.Name; Count = $_.Count } } | ConvertTo-Json")]
        [InlineData(@"$x = [xml](Get-Content a.xml); $x.SelectNodes('//item/name') | ForEach-Object { $_.InnerText }")]
        [InlineData(@"$r = Invoke-WebRequest http://localhost:3000 -UseBasicParsing; ""$($r.StatusCode) $($r.Content.Length)""")]
        [InlineData(@"for ($i = 0; $i -lt 20; $i++) { try { $r = Invoke-WebRequest http://localhost:3000/health -UseBasicParsing -TimeoutSec 2; if ($r.StatusCode -eq 200) { 'up'; break } } catch { Start-Sleep 1 } }")]
        [InlineData(@"$job = Start-Process node -ArgumentList 'server.js' -PassThru -NoNewWindow -RedirectStandardOutput out.log -RedirectStandardError err.log; Start-Sleep 3; Get-Content out.log; Stop-Process $job.Id")]
        [InlineData(@"function Test-Port($p) { (Test-NetConnection localhost -Port $p -WarningAction SilentlyContinue).TcpTestSucceeded }; Test-Port 3000")]
        [InlineData(@"function Build { param([string]$Config) dotnet build -c $Config }; Build -Config Release")]
        [InlineData(@"$tests = 'a','b'; $failed = @(); foreach ($t in $tests) { node ""tests\$t.js""; if ($LASTEXITCODE -ne 0) { $failed += $t } }; ""failed: $($failed -join ', ')""")]
        [InlineData(@"1..5 | ForEach-Object { ""$_,$($_ * 2)"" } | Set-Content table.csv")]
        [InlineData(@"$sb = [System.Text.StringBuilder]::new(); 1..3 | ForEach-Object { [void]$sb.AppendLine(""line $_"") }; $sb.ToString() | Set-Content lines.txt")]
        [InlineData(@"$bytes = [IO.File]::ReadAllBytes(""$PWD\a.bin""); $bytes.Length; ($bytes[0..3] | ForEach-Object { $_.ToString('X2') }) -join ' '")]
        [InlineData(@"$t = Get-Date -Format 'yyyyMMdd-HHmmss'; Copy-Item app.db ""backup\app-$t.db""")]
        [InlineData(@"$v = '1.2.3'; Compress-Archive -Path dist\* -DestinationPath ""release\app-$v.zip"" -Force")]
        [InlineData(@"$v = (Get-Content package.json -Raw | ConvertFrom-Json).version; Write-Output ""version $v""")]
        [InlineData(@"if ((Get-Content a.txt -Raw) -match 'version = (\d+)') { $Matches[1] }")]
        [InlineData(@"Select-String -Path (Get-ChildItem src -Recurse -Include *.ts,*.tsx) -Pattern 'useState' | Group-Object Path | Select-Object Count, Name")]
        [InlineData(@"Get-ChildItem src -Recurse -Filter *.ts | Select-String -Pattern ""from '\.\./"" | ForEach-Object { ""$($_.Filename):$($_.LineNumber)"" }")]
        [InlineData(@"rg -n ""\.\./"" src; rg --files -g '*.md'")]
        [InlineData(@"findstr /s /n /c:""../"" *.js")]
        [InlineData(@"docker build -t app . ; docker run --rm -p 8080:80 -e NODE_ENV=production app")]
        [InlineData(@"docker compose -f docker-compose.yml logs --tail=50 web")]
        [InlineData(@"cargo test -- --nocapture 2>&1 | Select-Object -Last 40; cargo clippy --all-targets -- -D warnings")]
        [InlineData(@"go build -o bin/app.exe ./cmd/app; go vet ./...")]
        [InlineData(@"mvn -q -DskipTests package; java -jar target/app.jar --server.port=8081")]
        [InlineData(@"gcc -Wall -O2 -o a.exe src/main.c -Iinclude -Llib -lm; .\a.exe 1 2 3")]
        [InlineData(@"cmake -S . -B build -DCMAKE_BUILD_TYPE=Release -G ""Visual Studio 17 2022"" -A x64")]
        [InlineData(@"terraform init; terraform plan -out=tf.plan")]
        [InlineData(@"cmd /c ""npm run build 2>&1""")]
        [InlineData(@"cmd /c ""cd src && npm test & cd .. && dir""")]
        [InlineData(@"cmd /c ""set NODE_ENV=test&& npm test""")]
        [InlineData(@"cmd /c ""echo %NODE_ENV% %CD%""")]
        [InlineData(@"Get-Process | Where-Object { $_.ProcessName -like '*node*' } | Select-Object Id, ProcessName, StartTime")]
        [InlineData(@"Get-CimInstance Win32_Processor | Select-Object Name, NumberOfCores")]
        [InlineData(@"$PSVersionTable.PSVersion.ToString(); [Environment]::OSVersion.VersionString; $env:PROCESSOR_ARCHITECTURE")]
        [InlineData(@"Write-Output ""$env:USERNAME on $env:COMPUTERNAME in $(Get-Location)""")]
        [InlineData(@"Get-Command node, npm, python -ErrorAction SilentlyContinue | Format-Table Name, Source")]
        [InlineData(@"(Get-Command python).Source; & (Get-Command python).Source --version")]
        [InlineData(@"$py = '.\.venv\Scripts\python.exe'; & $py -m pytest -q")]
        [InlineData(@"$exe = Get-ChildItem dist -Filter *.exe | Select-Object -First 1; & $exe.FullName --version")]
        [InlineData(@"if ($IsWindows -or $env:OS -eq 'Windows_NT') { 'windows' }")]
        [InlineData(@"$ErrorActionPreference='Stop'; try { npm run build; if ($LASTEXITCODE) { throw ""build failed: $LASTEXITCODE"" } } catch { Write-Host $_.Exception.Message; exit 1 } finally { Write-Host done }")]
        [InlineData(@"dotnet build | Out-Null; $LASTEXITCODE; dotnet run --no-build -- --input data\in.csv --output out\result.csv")]
        [InlineData(@"Get-Content app.log -Tail 100 | Where-Object { $_ -notmatch 'DEBUG' } | Out-String -Width 200")]
        [InlineData(@"Get-Content .env.example | ForEach-Object { $k,$v = $_ -split '=',2; ""$k is set"" }")]
        [InlineData(@"Copy-Item .env.example .env; (Get-Content .env) -replace 'PORT=.*','PORT=4000' | Set-Content .env")]
        [InlineData(@"$content = Get-Content index.html -Raw; if ($content -notmatch '</html>') { Write-Host 'cut off' }")]
        [InlineData(@"curl.exe -s -X POST http://localhost:3000/api/items -H ""Content-Type: application/json"" -d '{\""name\"":\""a/b\""}'")]
        [InlineData(@"Invoke-RestMethod -Uri ""http://localhost:3000/api/items?limit=5&sort=/name"" | ConvertTo-Json -Depth 4")]
        [InlineData(@"sqlite3 app.db "".schema"" ""select count(*) from users""")]
        [InlineData(@"magick in.png -resize 50% -quality 80 out.jpg")]
        [InlineData(@"tree /F src | Select-Object -First 50")]
        [InlineData(@"attrib -r src\a.txt; icacls src\a.txt")]
        [InlineData(@"wsl --list --verbose")]
        [InlineData(@"wsl ls -la src")]
        [InlineData(@"bash -c 'for f in src/*.sh; do bash -n $f; done'")]
        public void ALongerProjectCommandRunsWithoutAQuestion(string command)
        {
            bool leaves = CommandSafetyReviewer.ReferencesPathOutsideScope(command, _root, out string? offending);
            Assert.True(!leaves, "refused for " + offending);
        }
    }
}
