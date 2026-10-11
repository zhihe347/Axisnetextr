"""Validate native C# opening-priority outputs using the unchanged P1 validator, offline."""
import sys
import json
from pathlib import Path
sys.dont_write_bytecode = True
sys.path.insert(0, r'F:\PrecastSplitting\src\python')
from validation.validator_v1 import validate
cases = json.loads(Path(r'F:\EasyBIM\tests\opening-last-resort-p1.json').read_text(encoding='utf-8'))
assert len(cases) >= 3
for i, case in enumerate(cases):
    report = validate(case['problem'], case['solution'], case['ruleset'])
    assert report['is_feasible'], (i, report)
print('PASS unchanged offline P1 validator:', len(cases), 'native opening-preserving cases')
