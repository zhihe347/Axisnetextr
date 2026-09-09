# Sprint 1 positive control: 3D, 3-DOF linear spring model.
wipe
model BasicBuilder -ndm 3 -ndf 3

node 1 0.0 0.0 0.0
node 2 0.0 0.0 0.0
fix 1 1 1 1

uniaxialMaterial Elastic 1 2000.0
uniaxialMaterial Elastic 2 3000.0
uniaxialMaterial Elastic 3 4000.0
element zeroLength 1 1 2 -mat 1 2 3 -dir 1 2 3

timeSeries Linear 1
pattern Plain 1 1 {
    load 2 100.0 0.0 0.0
}

recorder Node -file displacement.txt -nodeRange 1 2 -dof 1 2 3 disp
recorder Node -file baseReaction.txt -node 1 -dof 1 2 3 reaction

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
if {$ok == 0} {
    puts $statusFile "status=passed"
    puts $statusFile "message=positive control passed"
} else {
    puts $statusFile "status=static_failed"
    puts $statusFile "message=positive control unexpectedly failed"
}
close $statusFile

wipe
if {$ok != 0} { exit 10 }
exit 0
