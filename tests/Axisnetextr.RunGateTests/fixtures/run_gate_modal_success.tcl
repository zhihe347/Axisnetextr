# Sprint 1 control for the production 3D static + six-mode status block.
wipe
model BasicBuilder -ndm 3 -ndf 6

node 1 0.0 0.0 0.0
fix 1 1 1 1 1 1 1
for {set i 2} {$i <= 8} {incr i} {
    node $i 0.0 0.0 0.0
    mass $i 1.0 1.0 1.0 1.0 1.0 1.0
    set command [list element zeroLength [expr $i - 1] 1 $i -mat]
    for {set dof 1} {$dof <= 6} {incr dof} {
        set matTag [expr ($i - 2) * 6 + $dof]
        uniaxialMaterial Elastic $matTag [expr 1000.0 * $matTag]
        lappend command $matTag
    }
    lappend command -dir 1 2 3 4 5 6
    eval $command
}

timeSeries Linear 1
pattern Plain 1 1 {
    load 2 100.0 0.0 0.0 0.0 0.0 0.0
}

recorder Node -file displacement.txt -nodeRange 1 8 -dof 1 2 3 disp
recorder Node -file baseReaction.txt -node 1 -dof 1 2 3 reaction

constraints Plain
numberer RCM
system BandGeneral
test NormDispIncr 1.0e-12 10 0
algorithm Linear
integrator LoadControl 0.1
analysis Static

proc writeAnalysisStatus {status analyzeCode message} {
    set cleanMessage [string map [list "\n" " " "\r" " " "=" ":"] $message]
    set statusFile [open "analysis_status.txt" "w"]
    puts $statusFile "schema_version=1"
    puts $statusFile "status=$status"
    puts $statusFile "analyze_return_code=$analyzeCode"
    puts $statusFile "message=$cleanMessage"
    close $statusFile
}

writeAnalysisStatus running -999 "analysis not started"
set ok [analyze 10]
if {$ok != 0} {
    writeAnalysisStatus static_failed $ok "static analysis failed"
    puts stderr "EASYBIM_G1_ANALYSIS_FAILED: analyze returned $ok"
    wipe
    exit 10
}

if {[catch {
    set lambda [eigen 6]
    if {[llength $lambda] != 6} { error "eigen did not return 6 values" }
    set pi 3.14159265359
    for {set i 0} {$i < 6} {incr i} {
        set lambdaI [lindex $lambda $i]
        if {![string is double -strict $lambdaI] || $lambdaI <= 0.0} { error "invalid eigenvalue at mode [expr $i+1]: $lambdaI" }
        set omega [expr sqrt($lambdaI)]
        set T [expr 2.0*$pi/$omega]
        set f [expr 1.0/$T]
        puts "Mode [expr $i+1]: T=$T s  f=$f Hz"
    }
    remove recorders
    for {set i 1} {$i <= 6} {incr i} {
        recorder Node -file eigen_mode$i.txt -nodeRange 1 8 -dof 1 2 3 "eigen $i"
    }
    record
    modalProperties -print
} modalError]} {
    writeAnalysisStatus modal_failed $ok $modalError
    puts stderr "EASYBIM_G1_MODAL_FAILED: $modalError"
    wipe
    exit 11
}

writeAnalysisStatus passed $ok "static and modal analysis passed"
wipe
exit 0
