#!/bin/bash
# Builds the installation guide: Word for people, PDF for the USER GUIDE button.
# Needs python3 + Pillow, node + docx, LibreOffice and the Liberation fonts. Set VERSION in mk.js first.
set -e
cd "$(dirname "$0")"
python3 ann.py
python3 -c "
import json,glob,os
from PIL import Image
json.dump({os.path.basename(f):dict(zip('wh',Image.open(f).size)) for f in glob.glob('img/*')},open('dims.json','w'))"
node mk.js && (zip -dq g.docx '*/' || true) && mv g.docx ../Forge.ai_Installation_Guide_he.docx
CODE="Liberation Mono" node mk.js && mv g.docx guide.docx
soffice --headless --convert-to pdf guide.docx >/dev/null
mv guide.pdf ../Forge.ai_User_Guide_he.pdf; rm -f guide.docx dims.json
