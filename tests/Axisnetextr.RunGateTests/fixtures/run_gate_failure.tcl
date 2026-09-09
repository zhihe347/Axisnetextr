# Sprint 1 negative control: intentionally singular model.
wipe
model BasicBuilder -ndm 3 -ndf 3

node 1 0.0 0.0 0.0
node 2 0.0 0.0 0.0
uniaxialMaterial Elastic 1 2000.0
uniaxialMaterial Elastic 2 3000.0
uniaxialMaterial Elastic 3 4000.0
element zeroLength 1 1 2 -mat 1 2 3 -dir 1 2 3

timeSeries Linear 1
pattern Plain 1 1 {
    load 2 100.0 0.0 0.0
}

constraints Plain
numberer RCM
system BandGeneral
test NormDispIncr 1.0e-12 10 0
algorithm Linear
integrator LoadControl 0.1
analysis Static

set ok [analyze 10]
set statusFile [open "analysis_status.txt" "w"]
puts $statusFile "schema_version=1"
puts $statusFile "analyze_return_code=$ok"
puts $statusFile "status=static_failed"
puts $statusFile "message=expected singular negative control"
close $statusFile

wipe
if {$ok == 0} { exit 20 }
exit 10
