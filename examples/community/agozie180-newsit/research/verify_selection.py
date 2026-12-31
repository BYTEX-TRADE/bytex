from pathlib import Path
import json
W=Path('.newsit-v3');P=Path(__file__).resolve().parent
reference=json.loads((P/'frozen-v3-selection.json').read_text())
actual=json.loads((W/'frozen-selection.json').read_text())
for k in ('selected','training_sha256','ranking_sha256'):
 if actual.get(k)!=reference.get(k):raise SystemExit('Historical selection differs: '+k+'; stop, preserve the new result and investigate.')
print('Historical selection and full training/ranking fingerprints agree with the original fixed rule.')
