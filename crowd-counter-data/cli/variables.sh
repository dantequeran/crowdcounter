# Variables comunes a los tres scripts. Cambia aqui la region o el nombre del proyecto.
export AWS_REGION=${AWS_REGION:-eu-west-1}
export AWS_DEFAULT_REGION=$AWS_REGION
ACCOUNT_ID=$(aws sts get-caller-identity --query Account --output text)
PROJECT=${PROJECT:-crowd-counter-data}
BUCKET=$PROJECT-$ACCOUNT_ID-$AWS_REGION
TABLE=$PROJECT-captures
ROLE=$PROJECT-lambda-role
FUNCTION=$PROJECT-fn
API_NAME=$PROJECT-api
STAGE=prod
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
STATE=$ROOT/.despliegue.env      # identificadores creados por desplegar.sh
