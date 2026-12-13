#!/usr/bin/env bash
# Elimina todas las piezas creadas por desplegar.sh, INCLUIDAS las capturas y las imagenes.
# Uso: bash cli/eliminar.sh --confirmar
set -uo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/variables.sh"
if [ "${1:-}" != "--confirmar" ]; then
  echo "Esto borra el bucket $BUCKET y la tabla $TABLE con todos sus datos. No se puede deshacer."
  echo "Para continuar: bash cli/eliminar.sh --confirmar"; exit 1
fi
if [ ! -f "$STATE" ]; then echo "No existe $STATE: no hay identificadores del despliegue. Consulta el apartado 10 del manual."; exit 1; fi
source "$STATE"
paso() { echo "- $1"; shift; "$@" >/dev/null || echo "  (no se pudo: revisalo a mano)"; }

if [ -n "${PLAN_ID:-}" ]; then
  [ -n "${KEY_ID:-}" ] && paso "clave fuera del plan" aws apigateway delete-usage-plan-key --usage-plan-id $PLAN_ID --key-id $KEY_ID
  paso "etapa fuera del plan" aws apigateway update-usage-plan --usage-plan-id $PLAN_ID \
    --patch-operations op=remove,path=/apiStages,value=$API_ID:$STAGE
  paso "plan de uso" aws apigateway delete-usage-plan --usage-plan-id $PLAN_ID
fi
[ -n "${KEY_ID:-}" ] && paso "API key" aws apigateway delete-api-key --api-key $KEY_ID
paso "API" aws apigateway delete-rest-api --rest-api-id $API_ID
paso "funcion" aws lambda delete-function --function-name $FUNCTION
paso "politica del rol" aws iam delete-role-policy --role-name $ROLE --policy-name datos
paso "politica basica del rol" aws iam detach-role-policy --role-name $ROLE \
  --policy-arn arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole
paso "rol" aws iam delete-role --role-name $ROLE
aws logs delete-log-group --log-group-name /aws/lambda/$FUNCTION >/dev/null 2>&1 || true
paso "contenido del bucket" aws s3 rm s3://$BUCKET --recursive
paso "bucket" aws s3api delete-bucket --bucket $BUCKET
paso "tabla" aws dynamodb delete-table --table-name $TABLE
rm -f "$STATE"
echo "Eliminacion terminada."
