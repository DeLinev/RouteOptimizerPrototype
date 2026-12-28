# Запускайте в окремому чистому клоні з PowerShell 7.
param([int]$Port=18083)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
if (Test-Path .env) {throw 'Використайте чистий клон без .env'}
$run='release-'+[guid]::NewGuid().ToString('N').Substring(0,10)
$out=New-Item -ItemType Directory -Path "TestResults/$run" -Force
$env:COMPOSE_PROJECT_NAME=$run
$env:APP_PORT="$Port"
$env:BASE_URL="http://localhost:$Port"
$env:DEMO_MODE='true'
$env:DB_NAME='RouteOptimizerDemo'
$env:DB_PASSWORD=[guid]::NewGuid().ToString('N')
foreach ($tenant in 'NORTH','WEST') {
  foreach ($role in 'ADMIN','DISPATCHER','DRIVER') {
    Set-Item "Env:$($tenant)_$($role)_PASSWORD" ([guid]::NewGuid().ToString('N'))
  }
}
function Confirm-ExitCode {
  if ($LASTEXITCODE -ne 0) {throw "Код завершення $LASTEXITCODE"}
}

try {
  & {
    git rev-parse HEAD
    dotnet --version
    node --version
    docker compose version
    dotnet build RouteOptimizer.slnx -c Release -m:1
    Confirm-ExitCode
    dotnet test tests/RouteOptimizer.Tests/RouteOptimizer.Tests.csproj -c Release --no-build --logger "junit;LogFilePath=$out/junit.xml" --collect "XPlat Code Coverage" --results-directory "$out"
    Confirm-ExitCode
    if (!(Test-Path "$out/junit.xml") -or !(Test-Path "$out/*/coverage.cobertura.xml")) {throw 'Немає звітів .NET'}
    npm.cmd --prefix web ci --no-audit --no-fund
    Confirm-ExitCode
    npm.cmd --prefix web run build
    Confirm-ExitCode
    docker compose config --quiet
    Confirm-ExitCode
    docker compose up -d --build --wait --wait-timeout 180
    Confirm-ExitCode
    docker compose ps
    Get-Content -Raw smoke.sh | docker compose exec -T web sh -s write
    Confirm-ExitCode
    docker compose restart app
    Confirm-ExitCode
    docker compose up -d --wait --wait-timeout 180
    Confirm-ExitCode
    # Reset twice with existing plan pairs. The smoke user's session and vehicle must survive both resets.
    $snapshotSql = @'
SELECT string_agg(id::text, ',' ORDER BY demo_key),
       (SELECT count(*) FROM plan_pairs WHERE plan_id = 42),
       (SELECT count(*) FROM plan_orders WHERE plan_id = 42)
FROM companies WHERE demo_key IN ('north','west');
'@
    $previous = docker compose exec -T db psql -U routes -d RouteOptimizerDemo -Atc $snapshotSql
    Confirm-ExitCode
    if ($previous -notmatch '^\d+,\d+\|1\|2$') {throw 'Missing demo companies or plan 42'}
    foreach ($attempt in 1..2) {
      docker compose run --rm -T app --reset-demo
      Confirm-ExitCode
      $current = docker compose exec -T db psql -U routes -d RouteOptimizerDemo -Atc $snapshotSql
      Confirm-ExitCode
      if ($current -notmatch '^\d+,\d+\|1\|2$' -or $current -eq $previous) {
        throw "Demo data was not restored on reset $attempt"
      }
      $previous = $current
    }
    Get-Content -Raw smoke.sh | docker compose exec -T web sh -s read
    Confirm-ExitCode
    $env:PLAYWRIGHT_JUNIT_OUTPUT_FILE="$out/browser.xml"
    npm.cmd --prefix web test -- --workers=2 --reporter=list,junit
    Confirm-ExitCode
    if (!(Test-Path "$out/browser.xml")) {throw 'Немає звіту браузера'}
    $control=@'
SELECT p.id,r->>'Status' status,jsonb_array_length(r->'Stops') stops,
 count(x) attempts,count(x) FILTER(WHERE x->>'Success'='true') delivered,
 count(distinct x->>'OrderId') distinct_orders
FROM plans p JOIN routing_results t ON t.plan_id=p.id
CROSS JOIN LATERAL jsonb_array_elements(t.result->'Routes') r
LEFT JOIN LATERAL jsonb_array_elements(r->'Execution'->'Receipts') x ON true
WHERE p.delivery='2026-11-07' GROUP BY p.id,r HAVING count(x)=2;
'@ | docker compose exec -T db psql -U routes -d RouteOptimizerDemo -v ON_ERROR_STOP=1 -At
    Confirm-ExitCode
    $control
    if (!($control -match '^[0-9]+[|]Completed[|]2[|]2[|]1[|]2$') -or
        !($control -match '^[0-9]+[|]InProgress[|]2[|]2[|]2[|]2$')) {
      throw 'Звіт не збігається з контрольними результатами доставок'
    }
    docker compose logs --no-color app | Set-Content "$out/main.log"
    foreach ($case in 'failure','timeout') {
      $env:MATRIX_FAILURE=if ($case -eq 'failure') {'true'} else {'false'}
      $env:MATRIX_DELAY_MS=if ($case -eq 'timeout') {'6000'} else {'0'}
      $env:EXPECT_MATRIX_ERROR=if ($case -eq 'timeout') {'Сплив строк'} else {'не повернув матрицю'}
      docker compose up -d --wait
      Confirm-ExitCode
      $env:PLAYWRIGHT_JUNIT_OUTPUT_FILE="$out/$case.xml"
      npm.cmd --prefix web test -- routes.spec.ts --reporter=list,junit
      Confirm-ExitCode
      docker compose logs --no-color app | Set-Content "$out/$case.log"
    }
  } 2>&1 | Tee-Object -FilePath "$out/verify.log"
} finally {
  docker compose logs --no-color app | Set-Content "$out/app.log"
  docker compose down --volumes
}
