#!/usr/bin/env bash
# Sube de nuevo el codigo de src/ a la funcion. Uso: bash cli/actualizar.sh
set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/variables.sh"
TMP=$(mktemp -d)
(cd "$ROOT/src" && zip -q "$TMP/function.zip" app.py core.py)
aws lambda update-function-code --function-name $FUNCTION --zip-file "fileb://$TMP/function.zip" >/dev/null
rm -rf "$TMP"
echo "Codigo actualizado en $FUNCTION"
