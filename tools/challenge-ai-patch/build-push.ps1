$ErrorActionPreference = 'Stop'
$user = $env:DOCKERHUB_USER
$token = $env:DOCKERHUB_TOKEN
if ([string]::IsNullOrWhiteSpace($user) -or [string]::IsNullOrWhiteSpace($token)) {
    throw '请先设置 DOCKERHUB_USER 与 DOCKERHUB_TOKEN 环境变量'
}
$tag = '4c69/xj-pypin:3.8-ai'
$token | docker login -u $user --password-stdin
if ($LASTEXITCODE -ne 0) { throw 'docker login 失败' }
Push-Location (Join-Path $PSScriptRoot 'xj-pypin')
docker build --pull -t $tag .
if ($LASTEXITCODE -ne 0) { throw 'docker build 失败' }
docker push $tag
if ($LASTEXITCODE -ne 0) { throw 'docker push 失败' }
Pop-Location
Write-Output "已推送: $tag"
