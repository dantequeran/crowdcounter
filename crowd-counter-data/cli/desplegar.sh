#!/usr/bin/env bash
# Crea todas las piezas con AWS CLI. Uso: bash cli/desplegar.sh
set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/variables.sh"
if [ -f "$STATE" ]; then echo "Ya existe $STATE: hay un despliegue previo. Ejecuta antes cli/eliminar.sh."; exit 1; fi
TMP=$(mktemp -d)

echo "1/7 Bucket S3: $BUCKET"
if [ "$AWS_REGION" = "us-east-1" ]; then aws s3api create-bucket --bucket $BUCKET >/dev/null
else aws s3api create-bucket --bucket $BUCKET \
  --create-bucket-configuration LocationConstraint=$AWS_REGION >/dev/null; fi
aws s3api put-public-access-block --bucket $BUCKET \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
aws s3api put-bucket-encryption --bucket $BUCKET \
  --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"}}]}'
aws s3api put-bucket-lifecycle-configuration --bucket $BUCKET \
  --lifecycle-configuration '{"Rules":[{"ID":"ExpireExports","Status":"Enabled","Filter":{"Prefix":"exports/"},"Expiration":{"Days":30}}]}'

echo "2/7 Tabla DynamoDB: $TABLE"
aws dynamodb create-table --table-name $TABLE \
  --billing-mode PAY_PER_REQUEST \
  --attribute-definitions AttributeName=captureId,AttributeType=S AttributeName=day,AttributeType=S AttributeName=receivedAt,AttributeType=S \
  --key-schema AttributeName=captureId,KeyType=HASH \
  --global-secondary-indexes '[{"IndexName":"byDay","KeySchema":[{"AttributeName":"day","KeyType":"HASH"},{"AttributeName":"receivedAt","KeyType":"RANGE"}],"Projection":{"ProjectionType":"ALL"}}]' >/dev/null
aws dynamodb wait table-exists --table-name $TABLE

echo "3/7 Rol IAM: $ROLE"
sed -e "s/BUCKET/$BUCKET/g" -e "s/REGION/$AWS_REGION/g" -e "s/CUENTA/$ACCOUNT_ID/g" -e "s/TABLA/$TABLE/g" \
  "$ROOT/iam/permisos.template.json" > "$TMP/permisos.json"
aws iam create-role --role-name $ROLE \
  --assume-role-policy-document "file://$ROOT/iam/trust-policy.json" >/dev/null
aws iam attach-role-policy --role-name $ROLE \
  --policy-arn arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole
aws iam put-role-policy --role-name $ROLE --policy-name datos --policy-document "file://$TMP/permisos.json"
ROLE_ARN=$(aws iam get-role --role-name $ROLE --query Role.Arn --output text)
sleep ${ESPERA_ROL:-10}          # el rol tarda unos segundos en estar disponible para Lambda

echo "4/7 Funcion Lambda: $FUNCTION"
(cd "$ROOT/src" && zip -q "$TMP/function.zip" app.py core.py)
aws lambda create-function --function-name $FUNCTION \
  --runtime python3.13 --architectures arm64 --handler app.handler \
  --role $ROLE_ARN --zip-file "fileb://$TMP/function.zip" \
  --timeout 29 --memory-size 1024 \
  --environment "Variables={TABLE=$TABLE,BUCKET=$BUCKET,URL_TTL=3600}" >/dev/null
aws lambda wait function-active-v2 --function-name $FUNCTION
FUNCTION_ARN=$(aws lambda get-function --function-name $FUNCTION --query Configuration.FunctionArn --output text)

echo "5/7 API y rutas: $API_NAME"
API_ID=$(aws apigateway create-rest-api --name $API_NAME \
  --endpoint-configuration types=REGIONAL --query id --output text)
echo "API_ID=$API_ID" > "$STATE"
ROOT_ID=$(aws apigateway get-resources --rest-api-id $API_ID --query "items[?path=='/'].id" --output text)
URI=arn:aws:apigateway:$AWS_REGION:lambda:path/2015-03-31/functions/$FUNCTION_ARN/invocations

crear_ruta() {   # $1 = ruta (captures|export)   $2 = metodo (POST|GET)
  local RES_ID
  RES_ID=$(aws apigateway create-resource --rest-api-id $API_ID --parent-id $ROOT_ID \
    --path-part $1 --query id --output text)
  aws apigateway put-method --rest-api-id $API_ID --resource-id $RES_ID \
    --http-method $2 --authorization-type NONE --api-key-required >/dev/null
  aws apigateway put-integration --rest-api-id $API_ID --resource-id $RES_ID \
    --http-method $2 --type AWS_PROXY --integration-http-method POST --uri $URI >/dev/null
  aws lambda add-permission --function-name $FUNCTION --statement-id apigw-$1 \
    --action lambda:InvokeFunction --principal apigateway.amazonaws.com \
    --source-arn "arn:aws:execute-api:$AWS_REGION:$ACCOUNT_ID:$API_ID/*/$2/$1" >/dev/null
}
crear_ruta captures POST
crear_ruta export GET

echo "6/7 Etapa: $STAGE"
aws apigateway create-deployment --rest-api-id $API_ID --stage-name $STAGE >/dev/null

echo "7/7 API key y plan de uso"
PLAN_ID=$(aws apigateway create-usage-plan --name $PROJECT-plan \
  --throttle rateLimit=10,burstLimit=20 --quota limit=50000,period=DAY \
  --api-stages apiId=$API_ID,stage=$STAGE --query id --output text)
echo "PLAN_ID=$PLAN_ID" >> "$STATE"
KEY_ID=$(aws apigateway create-api-key --name $PROJECT-key --enabled --query id --output text)
echo "KEY_ID=$KEY_ID" >> "$STATE"
aws apigateway create-usage-plan-key --usage-plan-id $PLAN_ID --key-id $KEY_ID --key-type API_KEY >/dev/null
rm -rf "$TMP"

echo
echo "apiBaseUrl = https://$API_ID.execute-api.$AWS_REGION.amazonaws.com/$STAGE"
echo "apiKey     = $(aws apigateway get-api-key --api-key $KEY_ID --include-value --query value --output text)"
echo "TableName  = $TABLE"
echo "BucketName = $BUCKET"
