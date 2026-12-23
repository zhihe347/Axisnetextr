$ErrorActionPreference='Stop'
. "$PSScriptRoot\VerifyEconomicQuantities.ps1"
$p=[Axisnetextr.RebarProject]::new();$p.Model.Fingerprint='test'
foreach($kind in @('wall','slab')){
 $m=[Axisnetextr.RebarMember]::new();$m.Uid=$kind;$m.Kind=$kind;$m.Thickness=200;$p.Model.Members.Add($m)
 $d=[Axisnetextr.RebarDraft]::new();$d.MemberUid=$kind;$d.ModelFingerprint='test';$d.Cover=25;$d.SteelGrade='HRB400'
 $faces=@('面 A','面 B');$directions=@('水平','竖向');if($kind -eq 'slab'){$faces=@('顶面','底面');$directions=@('X','Y');$d.Cover=20}
 foreach($face in $faces){foreach($direction in $directions){$g=[Axisnetextr.RebarGroup]::new();$g.Face=$face;$g.Direction=$direction;$g.Diameter=12;$g.Spacing=200;$g.Locked=$true;$g.CentreDepth=50;$d.Groups.Add($g);$m.ExistingGroups.Add($g)}}
 $p.Drafts.Add($d)
}
[Axisnetextr.RebarWorkflow]::ApplyLayerSettings($p,'水平','X','Y',0)
if($p.Drafts[0].Groups[0].CentreDepth -ne 31 -or $p.Drafts[0].Groups[1].CentreDepth -ne 43){throw 'Wall computed depths incorrect'}
if($p.Drafts[1].Groups[0].CentreDepth -ne 26 -or $p.Drafts[1].Groups[1].CentreDepth -ne 38 -or $p.Drafts[1].Groups[3].CentreDepth -ne 26){throw 'Slab face orders incorrect'}
if($p.Drafts.Groups|Where-Object {-not $_.Locked -or $_.Spacing -ne 200 -or $_.Diameter -ne 12}){throw 'Existing reinforcement modified'}
[Axisnetextr.RebarWorkflow]::ApplyGlobalSettings($p,'HRB400',30,25)
if($p.Drafts[0].Groups[0].CentreDepth -ne 36 -or $p.Drafts[0].Groups[1].CentreDepth -ne 48){throw 'Cover change did not recompute'}
$d=[Axisnetextr.RebarWorkflow]::EditDraft($p,$p.Model.Members[0]);$d.Groups[0].Locked=$false;$d.Groups[0].Diameter=16;[Axisnetextr.RebarWorkflow]::SaveDraft($p,$d)
$d=$p.Drafts|Where-Object MemberUid -eq 'wall'
if($d.Groups[0].CentreDepth -ne 38 -or $d.Groups[1].CentreDepth -ne 52 -or -not $d.Groups[1].Locked){throw 'Diameter update failed to recompute locked inner layer'}
$before=[Newtonsoft.Json.JsonConvert]::SerializeObject($p);$rejected=$false
try{[Axisnetextr.RebarWorkflow]::ApplyLayerSettings($p,'水平','X','Y',150)}catch{$rejected=$true}
if(-not $rejected -or [Newtonsoft.Json.JsonConvert]::SerializeObject($p) -ne $before){throw 'Invalid settings partially modified project'}

'PASS automatic face depths, wall/slab covers, diameter changes, locks and atomic invalid-setting rejection'