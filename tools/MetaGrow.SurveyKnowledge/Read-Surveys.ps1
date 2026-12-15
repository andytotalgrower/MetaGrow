# Pipe only to the local builder. The refresh shares its fixed SELECTs with MetaGrow.Api.
# Do not redirect: the in-memory input includes private notes and historical wording.
param([Parameter(Mandatory)][ValidateSet('Library','Cases','Versions','Score','Candidates','Refresh')][string]$Mode,
      [switch]$Followup)
$ErrorActionPreference = 'Stop'
# Rolling snapshots are separate from every frozen comparison. The cutoff uses the local Brisbane day.
$refresh = $Mode -eq 'Refresh'
if ($refresh) {
    if ($Followup) {throw 'A refresh cannot include study parameters.'}
    $cutoff = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTime]::UtcNow,'Australia/Brisbane').Date.AddDays(1)
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$holdout = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'evaluation.json') -Raw | ConvertFrom-Json
# Restrict dynamic SQL fragments to the integer IDs of the frozen blind sample.
$bananas = (@($holdout.original.B + $holdout.independent.B) | ForEach-Object { [int]$_ }) -join ','
$multi = (@($holdout.original.M + $holdout.independent.M) | ForEach-Object { [int]$_ }) -join ','
# Freeze both panels before extracting any history for phases 4–7.
if ($Followup) {
    $extra = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Next/sample.json') -Raw | ConvertFrom-Json
    $bananas += ',' + (($extra.B | ForEach-Object { [int]$_ }) -join ',')
    $multi += ',' + (($extra.M | ForEach-Object { [int]$_ }) -join ',')
}
if (!$bananas -or !$multi) {throw 'Missing holdout'}
$runtime = Get-ChildItem -Directory 'C:/Program Files/dotnet/shared/Microsoft.AspNetCore.App' -Filter '10.*' |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
foreach ($name in 'Microsoft.Extensions.Configuration.UserSecrets','Microsoft.AspNetCore.Mvc.Core') {
    [void][System.Reflection.Assembly]::LoadFrom((Join-Path $runtime.FullName ($name+'.dll')))
}
$assembly = [System.Reflection.Assembly]::LoadFrom((Resolve-Path (Join-Path $root '../TgsApi.Core/bin/Debug/net10.0/TgsApi.Core.dll')).Path)
$service = [Activator]::CreateInstance($assembly.GetType('TgsApi.Core.Services.EncryptionService'))
$service.KI = 5
$settings = [System.Data.SqlClient.SqlConnectionStringBuilder]::new($service.Decrypt($env:TgsApiDbConnectionString))
$settings['ApplicationIntent']='ReadOnly'
$settings['Connect Timeout']=10
$settings['ConnectRetryCount']=0
$connection = [System.Data.SqlClient.SqlConnection]::new($settings.ConnectionString)
$OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

function Write-StudyRows([string]$Label,[string]$Query) {
    # FOR JSON PATH encodes newlines within notes. Join the fragments before passing a batch.
    $command = $connection.CreateCommand()
    $command.CommandTimeout = 150
    if ($refresh) { $command.Parameters.Add('@cutoff',[System.Data.SqlDbType]::Date).Value = $cutoff }
    $command.CommandText = "$Query FOR JSON PATH"
    $reader = $command.ExecuteReader()
    try {
        $json = [Text.StringBuilder]::new()
        while ($reader.Read()) { [void]$json.Append($reader.GetString(0)) }
        if (!$json.Length) { [void]$json.Append('[]') }
        Write-Output ('{"label":"' + $Label + '","rows":' + $json.ToString() + '}')
    } finally { $reader.Dispose(); $command.Dispose() }
}
try {
    $connection.Open()
    if ($connection.Database -ne 'totalgs') {throw 'Unexpected database'}
    if ($refresh) {
        # Use the server's ordered batches, including the final membership and version checks.
        $queries = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Next/RefreshQueries.json') -Raw | ConvertFrom-Json
        foreach ($batch in $queries) { Write-StudyRows $batch.Label $batch.Query }
        Write-Output '{"label":"complete","rows":[]}'
        return
    }
    if ($Mode -eq 'Candidates') {
        # Only eligibility, site and note availability. No report wording or grades inform selection.
        Write-StudyRows 'B' @"
SELECT v.VisitId id,v.PropertyId farm,'Banana' crop,CONVERT(char(10),v.VisitDate,23) dt,
 CASE WHEN EXISTS(SELECT 1 FROM dbo.TgsVisitPhoto p WHERE p.VisitId=v.VisitId AND LEN(CONVERT(nvarchar(max),p.Comments))>1) THEN 2
 WHEN EXISTS(SELECT 1 FROM dbo.TgsLeaf l WHERE l.VisitId=v.VisitId AND LEN(CONVERT(nvarchar(max),l.Notes))>1) THEN 1 ELSE 0 END notes
FROM dbo.TgsVisit v WHERE v.ReportStatusId=100 AND v.VisitId NOT IN ($bananas)
 AND v.VisitDate<'20261216' AND v.ModificationDate IS NOT NULL
 AND EXISTS(SELECT 1 FROM dbo.TgsVisitKeyFinding k WHERE k.VisitId=v.VisitId AND LEN(CONVERT(nvarchar(max),k.KeyFinding))>1)
 AND EXISTS(SELECT 1 FROM dbo.TgsLeaf l WHERE l.VisitId=v.VisitId AND l.PropertyId=v.PropertyId
 AND NOT EXISTS(SELECT 1 FROM dbo.TgsVisitPlantBlock x WHERE x.VisitId=v.VisitId AND x.BlockId=l.BlockId))
ORDER BY v.VisitId
"@
        Write-StudyRows 'M' @"
SELECT f.FarmSurveyId id,f.PropertyId farm,c.Description crop,CONVERT(char(10),f.FarmSurveyDate,23) dt,
 CASE WHEN EXISTS(SELECT 1 FROM dbo.TgsFarmSurveyPhoto p WHERE p.FarmSurveyId=f.FarmSurveyId AND LEN(CONVERT(nvarchar(max),p.Comments))>1) THEN 2
 WHEN EXISTS(SELECT 1 FROM dbo.TgsFarmSurveyComment p WHERE p.FarmSurveyId=f.FarmSurveyId AND LEN(CONVERT(nvarchar(max),p.Comments))>1) THEN 1 ELSE 0 END notes
FROM dbo.TgsFarmSurvey f JOIN dbo.TgsCropType c ON c.CropTypeId=f.CropTypeId
WHERE f.ReportStatusId=100 AND f.FarmSurveyId NOT IN ($multi) AND f.FarmSurveyDate<'20261216'
 AND COALESCE(f.StaffId,0)<>3017 AND LEN(CONCAT(f.KeyFindings1,f.KeyFindings2))>1
 AND LEN(CONCAT(f.PlantHealthComments,f.BeneficialPestComments,f.DiseaseComments,f.SoilMoistureComments))>1
 AND EXISTS(SELECT 1 FROM dbo.TgsFarmSurveyValue v JOIN dbo.TgsCropBlock b ON v.CropBlockId=b.CropBlockId AND b.IsActive=1
 JOIN dbo.TgsFarmSurveyBlock s ON s.FarmSurveyId=v.FarmSurveyId AND s.CropBlockId=v.CropBlockId
 WHERE v.FarmSurveyId=f.FarmSurveyId AND v.ValueNumeric>0)
ORDER BY f.FarmSurveyId
"@
        Write-Output '{"label":"complete","rows":[]}'
        return
    }
    $bs = "v.VisitId IN ($bananas)"
    $ms = "f.FarmSurveyId IN ($multi)"
    if ($Mode -eq 'Library') {
        # Include all completed visits with a written report, not just those with usable prose.
        $bs = "v.VisitId NOT IN ($bananas) AND v.VisitDate<'20261216' AND v.ModificationDate IS NOT NULL AND EXISTS (SELECT 1 FROM dbo.TgsVisitKeyFinding k WHERE k.VisitId=v.VisitId AND LEN(CONVERT(nvarchar(max),k.KeyFinding))>1)"
        $ms = "f.FarmSurveyId NOT IN ($multi) AND f.FarmSurveyDate<'20261216' AND LEN(CONCAT(f.KeyFindings1,f.KeyFindings2,f.PlantHealthComments,f.BeneficialPestComments,f.DiseaseComments,f.SoilMoistureComments))>1"
    }
    $bs = "v.ReportStatusId=100 AND " + $bs
    $ms = "f.ReportStatusId=100 AND " + $ms
    Write-StudyRows 'B' @"
SELECT v.VisitId id,v.PropertyId farm,v.StaffId staff,CONVERT(char(10),v.VisitDate,23) dt,
 CONVERT(varchar(23),v.ModificationDate,121) ver,'Banana' crop,0 app
FROM dbo.TgsVisit v WHERE $bs ORDER BY v.VisitId
"@
    Write-StudyRows 'M' @"
SELECT f.FarmSurveyId id,f.PropertyId farm,f.StaffId staff,CONVERT(char(10),f.FarmSurveyDate,23) dt,
 CONVERT(varchar(23),COALESCE(f.ModificationDate,f.CreationDate),121) ver,c.Description crop,f.ApplicationId app
FROM dbo.TgsFarmSurvey f JOIN dbo.TgsCropType c ON c.CropTypeId=f.CropTypeId WHERE $ms ORDER BY f.FarmSurveyId
"@
    if ($Mode -eq 'Score') {
        # Offline scoring only. The evidence builder refuses prose batches and the model
        # runner has no SQL connection or access to this pipe.
        Write-StudyRows 'Bprose' @"
SELECT v.VisitId id,k.SequenceNo seq,k.KeyFinding K FROM dbo.TgsVisit v
 JOIN dbo.TgsVisitKeyFinding k ON k.VisitId=v.VisitId
 WHERE $bs AND LEN(CONVERT(nvarchar(max),k.KeyFinding))>0 ORDER BY v.VisitId,k.SequenceNo,k.KeyFindingId
"@
        Write-StudyRows 'Mprose' @"
SELECT f.FarmSurveyId id,CONCAT(f.KeyFindings1,CHAR(10),f.KeyFindings2) K,
 f.PlantHealthComments H,f.BeneficialPestComments P,f.DiseaseComments D,f.SoilMoistureComments S
 FROM dbo.TgsFarmSurvey f WHERE $ms ORDER BY f.FarmSurveyId
"@
        if ($Followup) {
            # Only the local scorer may see the submitted supporting comments.
            Write-StudyRows 'Bcomments' @"
SELECT v.VisitId id,CONCAT(v.VisitComments,CHAR(10),v.VisitNb) C FROM dbo.TgsVisit v WHERE $bs ORDER BY v.VisitId
"@
        }
        Write-Output '{"label":"complete","rows":[]}'
        return
    }
    if ($Mode -eq 'Library') {
        # The author signal requires a matching pre-send audit snapshot as well as assignment.
        Write-StudyRows 'Mprose' @"
SELECT f.FarmSurveyId id,CONCAT(f.KeyFindings1,CHAR(10),f.KeyFindings2) K,f.PlantHealthComments H,
 f.BeneficialPestComments P,f.DiseaseComments D,f.SoilMoistureComments S,
 CASE WHEN f.StaffId=3017 AND EXISTS (
 SELECT 1 FROM dbo.TgsFarmSurveyAudit a WHERE a.FarmSurveyId=f.FarmSurveyId
 AND a.ReportStatusId IN (10,20,30) AND a.ModifiedBy IN ('anthony@totalgrower.com.au','anthony@metagen.com.au')
 AND COALESCE(a.ModificationDate,a.CreationDate)<=COALESCE(f.ModificationDate,f.CreationDate)
 AND COALESCE(CONVERT(nvarchar(max),a.KeyFindings1),'')=COALESCE(CONVERT(nvarchar(max),f.KeyFindings1),'')
 AND COALESCE(CONVERT(nvarchar(max),a.KeyFindings2),'')=COALESCE(CONVERT(nvarchar(max),f.KeyFindings2),'')
 AND COALESCE(CONVERT(nvarchar(max),a.PlantHealthComments),'')=COALESCE(CONVERT(nvarchar(max),f.PlantHealthComments),'')
 AND COALESCE(CONVERT(nvarchar(max),a.BeneficialPestComments),'')=COALESCE(CONVERT(nvarchar(max),f.BeneficialPestComments),'')
 AND COALESCE(CONVERT(nvarchar(max),a.DiseaseComments),'')=COALESCE(CONVERT(nvarchar(max),f.DiseaseComments),'')
 AND COALESCE(CONVERT(nvarchar(max),a.SoilMoistureComments),'')=COALESCE(CONVERT(nvarchar(max),f.SoilMoistureComments),'')
 ) THEN 1 ELSE 0 END preferred
FROM dbo.TgsFarmSurvey f WHERE $ms ORDER BY f.FarmSurveyId
"@
        Write-StudyRows 'Bprose' @"
SELECT v.VisitId id,k.KeyFinding K FROM dbo.TgsVisit v JOIN dbo.TgsVisitKeyFinding k ON v.VisitId=k.VisitId
WHERE $bs ORDER BY v.VisitId,k.SequenceNo,k.KeyFindingId
"@
        Write-StudyRows 'Bcomments' @"
SELECT v.VisitId id,CONCAT(v.VisitComments,CHAR(10),v.VisitNb) C FROM dbo.TgsVisit v WHERE $bs ORDER BY v.VisitId
"@
    }
    if ($Mode -ne 'Versions') {
        # Keep current photo captions separate from plant notes. No binary data or file paths.
        Write-StudyRows 'Mnotes' @"
SELECT f.FarmSurveyId id,p.CropBlockId b,p.PlantNo plant,p.Comments note,'caption' kind
 FROM dbo.TgsFarmSurvey f JOIN dbo.TgsFarmSurveyPhoto p ON f.FarmSurveyId=p.FarmSurveyId
 WHERE $ms AND LEN(CONVERT(nvarchar(max),p.Comments))>1 ORDER BY f.FarmSurveyId,p.PhotoId
"@
        Write-StudyRows 'Mplant' @"
SELECT f.FarmSurveyId id,p.CropBlockId b,p.PlantNo plant,p.Comments note,'note' kind
 FROM dbo.TgsFarmSurvey f JOIN dbo.TgsFarmSurveyComment p ON f.FarmSurveyId=p.FarmSurveyId
 WHERE $ms AND LEN(CONVERT(nvarchar(max),p.Comments))>1 ORDER BY f.FarmSurveyId,p.FarmSurveyCommentId
"@
        Write-StudyRows 'Bnotes' @"
SELECT v.VisitId id,p.BlockId b,p.PlantNo plant,p.Comments note,'caption' kind
 FROM dbo.TgsVisit v JOIN dbo.TgsVisitPhoto p ON v.VisitId=p.VisitId
 WHERE $bs AND LEN(CONVERT(nvarchar(max),p.Comments))>1 ORDER BY v.VisitId,p.PhotoId
"@
        Write-StudyRows 'Bplant' @"
SELECT v.VisitId id,p.BlockId b,p.PlantNo plant,p.Notes note,'note' kind
 FROM dbo.TgsVisit v JOIN dbo.TgsLeaf p ON v.VisitId=p.VisitId
 WHERE $bs AND LEN(CONVERT(nvarchar(max),p.Notes))>1 ORDER BY v.VisitId,p.LeafId
"@
    }
    if ($Mode -ne 'Versions') {
        # Each row retains block scope. Excluded blocks, prior programmes and customer fields never enter the graph.
        if ($Mode -eq 'Cases') {
            # Bring over measurement data only. Never read the earlier visit's submitted answers.
            Write-StudyRows 'Bprior' @"
SELECT v.VisitId id,l.BlockId b,l.PlantNo plant,r.Rating rating,s.LER ler,s.SE se,s.YSLpc ypc,s.BPLpc bpc,
 l.StemDecay stem,l.RustThrips rt,l.RedSpider mite,l.Speckle speck,l.SoilMoisture moisture,l.Production prod,
 l.ThirdTopHand topHand,l.SecondBottomHand bottomHand,l.ScabMothBunch scab
FROM dbo.TgsVisit v CROSS APPLY (
 SELECT TOP(1) h.VisitId FROM dbo.TgsVisit h WHERE h.PropertyId=v.PropertyId AND h.VisitDate<v.VisitDate
 AND h.ReportStatusId=100 AND h.ModificationDate<v.VisitDate AND h.VisitDate>=DATEADD(day,-90,v.VisitDate)
 ORDER BY h.VisitDate DESC,h.VisitId DESC) prior
JOIN dbo.TgsLeaf l ON l.VisitId=prior.VisitId AND l.PropertyId=v.PropertyId
LEFT JOIN dbo.TgsBlockSum s ON s.VisitId=prior.VisitId AND s.BlockId=l.BlockId AND s.PropertyId=v.PropertyId
LEFT JOIN dbo.TgsBlockRating r ON r.VisitId=prior.VisitId AND r.BlockId=l.BlockId
WHERE $bs AND NOT EXISTS (SELECT 1 FROM dbo.TgsVisitPlantBlock x WHERE x.VisitId=prior.VisitId AND x.BlockId=l.BlockId)
ORDER BY v.VisitId,l.BlockId,l.PlantNo,l.LeafId
"@
        }
        Write-StudyRows 'Bfields' @"
SELECT v.VisitId id,l.BlockId b,l.PlantNo plant,r.Rating rating,s.LER ler,s.SE se,s.YSLpc ypc,s.BPLpc bpc,
 l.StemDecay stem,l.RustThrips rt,l.RedSpider mite,l.Speckle speck,l.SoilMoisture moisture,l.Production prod,
 l.ThirdTopHand topHand,l.SecondBottomHand bottomHand,l.ScabMothBunch scab,l.BorerTunnelling tunnel,
 l.BorerLiveLarvae larvae,l.BorerFalloutDamage fallout,l.NematodeDamageOnRoots roots
FROM dbo.TgsVisit v JOIN dbo.TgsLeaf l ON l.VisitId=v.VisitId AND l.PropertyId=v.PropertyId
LEFT JOIN dbo.TgsBlockSum s ON s.VisitId=v.VisitId AND s.BlockId=l.BlockId AND s.PropertyId=v.PropertyId
LEFT JOIN dbo.TgsBlockRating r ON r.VisitId=v.VisitId AND r.BlockId=l.BlockId
WHERE $bs AND NOT EXISTS (SELECT 1 FROM dbo.TgsVisitPlantBlock x WHERE x.VisitId=v.VisitId AND x.BlockId=l.BlockId)
ORDER BY v.VisitId,l.BlockId,l.PlantNo,l.LeafId
"@
        # Historical metrics only seed ranking by observed topic. Never use modern block definitions to infer historical pressure.
        if ($Mode -eq 'Library' -and !$Followup) {
            Write-StudyRows 'Mfields' @"
WITH readings AS (
 SELECT f.FarmSurveyId id,s.CropBlockId b,v.ApplicationParameterId param,c.CollectionParameterName label,g.GroupCode grp,
 v.ValueNumeric x,v.PlantNo plant,MAX(v.PlantNo) OVER(PARTITION BY f.FarmSurveyId,s.CropBlockId,v.ApplicationParameterId) lastplant
 FROM dbo.TgsFarmSurvey f JOIN dbo.TgsFarmSurveyBlock s ON s.FarmSurveyId=f.FarmSurveyId
 JOIN dbo.TgsFarmSurveyValue v ON v.FarmSurveyId=f.FarmSurveyId AND v.CropBlockId=s.CropBlockId
 JOIN dbo.TgsApplicationParameter p ON p.ApplicationParameterId=v.ApplicationParameterId
 JOIN dbo.TgsCollectionParameter c ON c.CollectionParameterId=p.CollectionParameterId
 JOIN dbo.TgsApplicationGroup g ON g.ApplicationGroupId=p.ApplicationGroupId AND g.ApplicationId=f.ApplicationId
 WHERE $ms)
SELECT id,b,label,grp,COUNT(DISTINCT plant) n FROM readings
 WHERE x>0 AND (grp<>'GRO' OR plant=lastplant) GROUP BY id,b,label,grp ORDER BY id,b,label,grp
"@
        } else {
            # The trial uses the same two score functions and last-plant growth rule as the existing report.
            # Identical reading definitions for both snapshots, including parameter ID and block.
            foreach ($batch in 'Mfields','Mprior') {
                # The follow-up learns from complete score histories, using the same calculations as the cases.
                if ($Mode -eq 'Library' -and $batch -eq 'Mprior') {continue}
                $join = 'JOIN dbo.TgsFarmSurveyBlock s ON s.FarmSurveyId=f.FarmSurveyId'
                if ($batch -eq 'Mprior') {
                    $join = @"
 CROSS APPLY (SELECT TOP(1) h.FarmSurveyId FROM dbo.TgsFarmSurvey h WHERE h.PropertyId=f.PropertyId
 AND h.CropTypeId=f.CropTypeId AND h.ApplicationId=f.ApplicationId AND h.ReportStatusId=100
 AND h.FarmSurveyDate<f.FarmSurveyDate AND h.FarmSurveyDate>=DATEADD(day,-90,f.FarmSurveyDate)
 AND COALESCE(h.ModificationDate,h.CreationDate)<f.FarmSurveyDate
 ORDER BY h.FarmSurveyDate DESC,h.FarmSurveyId DESC) prior
 JOIN dbo.TgsFarmSurveyBlock s ON s.FarmSurveyId=prior.FarmSurveyId
"@
                }
            Write-StudyRows $batch @"
WITH readings AS (
 SELECT f.FarmSurveyId id,s.CropBlockId b,v.ApplicationParameterId param,c.CollectionParameterName label,g.GroupCode grp,
 v.ValueNumeric x,v.PlantNo plant,MAX(v.PlantNo) OVER(PARTITION BY f.FarmSurveyId,s.CropBlockId,v.ApplicationParameterId) lastplant,
 c.MaxValue mx,c.CollectionParameterCalculationId calc,b.NoPlants plants,CONVERT(int,b.IsActive) activeBlock
 FROM dbo.TgsFarmSurvey f $join
 JOIN dbo.TgsCropBlock b ON b.CropBlockId=s.CropBlockId AND b.IsActive=1
 JOIN dbo.TgsFarmSurveyValue v ON v.FarmSurveyId=s.FarmSurveyId AND v.CropBlockId=s.CropBlockId
 JOIN dbo.TgsApplicationParameter p ON p.ApplicationParameterId=v.ApplicationParameterId
 JOIN dbo.TgsCollectionParameter c ON c.CollectionParameterId=p.CollectionParameterId
 JOIN dbo.TgsApplicationGroup g ON g.ApplicationGroupId=p.ApplicationGroupId AND g.ApplicationId=f.ApplicationId
 WHERE $ms)
SELECT id,b,label,grp,param,MAX(plants) plants,COUNT(DISTINCT plant) n,
 CASE WHEN MAX(activeBlock)=0 THEN NULL
 WHEN grp='GRO' THEN dbo.TgsGetMultiCropSurveyValueGrowth(MAX(calc),MAX(mx),MAX(x),1)
 ELSE dbo.TgsGetMultiCropSurveyValue(MAX(calc),MAX(plants),MAX(mx),SUM(x),COUNT(*)) END score
 FROM readings WHERE x>0 AND (grp<>'GRO' OR plant=lastplant)
 GROUP BY id,b,label,grp,param ORDER BY id,b,label,grp,param
"@
            }
        }
    }
    Write-Output '{"label":"complete","rows":[]}'
} finally { $connection.Dispose() }
