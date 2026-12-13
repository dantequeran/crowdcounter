# Crowd Counter Data — Manual de despliegue en AWS

Guía completa para montar el backend de recepción y explotación de capturas, por tres vías:

| Vía | Cuándo usarla | Tiempo orientativo |
|---|---|---|
| **A. SAM CLI** | Recomendada. Un comando crea todas las piezas a partir de `template.yaml`. | 10 min |
| **B. AWS CLI, paso a paso** | Para entender o controlar cada pieza, o si no puedes instalar SAM. | 20 min |
| **C. Consola web** | Sin línea de comandos. | 40 min |

Las tres producen el mismo resultado. **Elige una sola**: si mezclas vías tendrás recursos duplicados.

## Estado de este manual

| Parte | Comprobación realizada |
|---|---|
| Comandos de la vía B (crear, actualizar, eliminar) | Ejecutados de principio a fin contra un AWS simulado (moto). La configuración resultante coincide con la tabla del apartado 2. |
| Vía A (`template.yaml`) | Plantilla validada con `cfn-lint`. |
| Vía C (consola) | **No comprobada**: escrita a partir de la configuración de la vía B. Los nombres de botones y pestañas de la consola cambian con frecuencia; guíate por los valores a introducir, no por el rótulo exacto. |
| Cuenta real de AWS | Ninguna de las tres vías se ha ejecutado en una cuenta real. |

El simulador no reproduce los permisos de IAM ni los tiempos de propagación de AWS. Los dos puntos donde una cuenta real puede comportarse distinto están marcados con «En cuenta real».

---

## 1. Arquitectura

### 1.1 Diagrama de componentes

```mermaid
flowchart LR
    subgraph Clientes
        APP["Aplicación Unity<br/>simulación o gafas"]
        AN["Analista"]
    end

    subgraph AWS["Cuenta de AWS · una región"]
        subgraph APIGW["API Gateway REST"]
            KEY["API key + plan de uso<br/>10 pet/s · 50 000/día"]
            R1["POST /captures"]
            R2["GET /export"]
        end
        FN["Lambda<br/>crowd-counter-data-fn<br/>Python 3.13 · arm64"]
        ROLE["Rol IAM<br/>permisos de la función"]
        S3[("S3<br/>images/ · exports/")]
        DB[("DynamoDB<br/>tabla + índice byDay")]
        LOG["CloudWatch Logs<br/>registro de ejecución"]
    end

    APP -->|"HTTPS + x-api-key"| KEY
    AN -->|"HTTPS + x-api-key"| KEY
    KEY --> R1
    KEY --> R2
    R1 -->|"integración proxy"| FN
    R2 -->|"integración proxy"| FN
    ROLE -.->|"asumido por"| FN
    FN -->|"PutObject / GetObject / DeleteObject"| S3
    FN -->|"PutItem / GetItem / Query"| DB
    FN -.->|"automático"| LOG
    AN -.->|"descarga CSV por URL prefirmada"| S3
```

### 1.2 Piezas a montar

| N.º | Pieza | Servicio | Función | Depende de |
|---|---|---|---|---|
| 1 | Bucket de datos | S3 | Guarda la imagen primaria, la preprocesada y los CSV exportados. | — |
| 2 | Tabla de capturas | DynamoDB | Una fila por captura; índice por día para exportar. | — |
| 3 | Rol de ejecución | IAM | Autoriza a la función a usar el bucket, la tabla y a escribir su registro. | 1, 2 |
| 4 | Función | Lambda | Código de recepción (`POST /captures`) y exportación (`GET /export`). | 1, 2, 3 |
| 5 | API | API Gateway REST | Expone las dos rutas por HTTPS y las conecta a la función. | 4 |
| 6 | Permiso de invocación | Lambda | Autoriza a API Gateway a llamar a la función. | 4, 5 |
| 7 | Etapa `prod` | API Gateway | Publica el API en una URL. | 5 |
| 8 | API key y plan de uso | API Gateway | Identifica al cliente y limita el consumo. | 7 |

El grupo de registros de CloudWatch lo crea Lambda por sí sola en la primera ejecución. No se publican métricas personalizadas.

### 1.3 Orden de montaje

```mermaid
flowchart LR
    A["1. Bucket S3"] --> C["3. Rol IAM"]
    B["2. Tabla DynamoDB"] --> C
    C --> D["4. Función Lambda"]
    D --> E["5. API y rutas"]
    E --> F["6. Permiso de invocación"]
    F --> G["7. Etapa prod"]
    G --> H["8. API key y plan de uso"]
    H --> I["9. Prueba"]
```

### 1.4 Flujo de una petición

```mermaid
sequenceDiagram
    participant C as Cliente
    participant G as API Gateway
    participant L as Lambda
    participant S as S3
    participant D as DynamoDB

    C->>G: POST /captures (x-api-key, JSON)
    G->>G: comprobar API key y cuota
    G->>L: evento proxy
    L->>L: validar y calcular el error de conteo
    L->>S: guardar imagen primaria y preprocesada
    L->>D: guardar registro (condicional: no duplica)
    L-->>C: 201 con el error de conteo

    C->>G: GET /export?from=…&to=…
    G->>L: evento proxy
    L->>D: consultar el índice byDay, día a día
    L->>S: escribir los dos CSV en exports/
    L-->>C: 200 con enlaces de descarga y resumen
```

---

## 2. Configuración de referencia

Estos son los valores que deben quedar al terminar, sea cual sea la vía. Úsala como lista de comprobación.

| Pieza | Parámetro | Valor |
|---|---|---|
| Bucket | Acceso público | Bloqueado por completo |
| Bucket | Cifrado | SSE-S3 (AES-256) |
| Bucket | Regla de ciclo de vida | Prefijo `exports/`, caducidad a los 30 días |
| Tabla | Clave de partición | `captureId` (String) |
| Tabla | Clave de ordenación | Ninguna |
| Tabla | Capacidad | Bajo demanda |
| Tabla | Índice global `byDay` | Partición `day` (String), ordenación `receivedAt` (String), proyección de todos los atributos |
| Rol | Entidad de confianza | `lambda.amazonaws.com` |
| Rol | Política administrada | `AWSLambdaBasicExecutionRole` |
| Rol | Permisos sobre el bucket | `s3:GetObject`, `s3:PutObject`, `s3:DeleteObject` en `bucket/*` |
| Rol | Permisos sobre la tabla | `dynamodb:PutItem`, `dynamodb:GetItem`, `dynamodb:Query` en la tabla y en `tabla/index/*` |
| Función | Entorno de ejecución | Python 3.13 |
| Función | Arquitectura | arm64 |
| Función | Controlador (handler) | `app.handler` |
| Función | Tiempo de espera | 29 s |
| Función | Memoria | 1024 MB |
| Función | Variables de entorno | `TABLE`, `BUCKET`, `URL_TTL=3600` |
| Función | Código | `app.py` y `core.py`, en la raíz del zip |
| API | Tipo | REST, punto de enlace regional |
| API | Rutas | `POST /captures` y `GET /export` |
| API | Integración | Proxy de Lambda, en las dos rutas |
| API | API key obligatoria | Sí, en las dos rutas |
| API | Etapa | `prod` |
| Plan de uso | Límite | 10 peticiones/s, ráfaga 20 |
| Plan de uso | Cuota | 50 000 peticiones al día |

Dos de estos valores no son arbitrarios:

- **29 s de tiempo de espera**: es el máximo que API Gateway espera a la función. Más no sirve de nada.
- **Nombres `captureId`, `day`, `receivedAt` y `byDay`**: el código los usa literalmente. Si los cambias, la función falla.

---

## 3. Requisitos previos

### 3.1 Cuenta y permisos

Necesitas un usuario o rol con permiso para crear recursos en S3, DynamoDB, IAM, Lambda y API Gateway (y CloudFormation si usas la vía A). Para una prueba, `AdministratorAccess` es lo más simple; no uses el usuario raíz.

### 3.2 Herramientas

| Vía | Herramientas |
|---|---|
| A | AWS CLI v2, AWS SAM CLI, y Python 3.13 o Docker |
| B | AWS CLI v2, `zip` y un intérprete Bash |
| C | Navegador y una utilidad para crear un zip |

Los comandos de este manual son de **Bash**. En Windows usa Git Bash, WSL o **AWS CloudShell** (el icono de terminal de la barra superior de la consola), que trae la CLI ya autenticada y evita instalar nada.

### 3.3 Credenciales (vías A y B)

```bash
aws configure                 # clave de acceso, secreto, región (p. ej. eu-west-3), formato json
aws sts get-caller-identity   # debe devolver tu cuenta
```

### 3.4 Código

En carpeta de componentes AWS y sitúate en la carpeta del backend:

```bash
cd crowd-counter-data
ls src        # app.py  core.py
```

### 3.5 Región

Usa la misma región en todos los pasos. Los ejemplos usan `eu-west-3` (Paris).

---

## 4. Vía A — SAM CLI

### Paso 1. Compilar

```bash
sam build                     # sin Python 3.13 instalado: sam build --use-container
```

### Paso 2. Desplegar

```bash
sam deploy --guided
```

| Pregunta | Respuesta |
|---|---|
| Stack Name | `crowd-counter-data` |
| AWS Region | `eu-west-3` |
| Parameter StageName | `prod` |
| Confirm changes before deploy | `y` |
| Allow SAM CLI IAM role creation | `y` |
| Disable rollback | `n` |
| DataFunction has no authentication. Is this okay? | `y` (aparece una vez por ruta; el acceso lo controla la API key) |
| Save arguments to configuration file | `y` |

### Paso 3. Recoger los datos

```bash
aws cloudformation describe-stacks --stack-name crowd-counter-data \
  --query "Stacks[0].Outputs[].[OutputKey,OutputValue]" --output table

aws apigateway get-api-key --include-value --api-key <ApiKeyId> --query value --output text
```

| Salida | Uso |
|---|---|
| `ApiBaseUrl` | `apiBaseUrl` en la aplicación |
| `ApiKeyId` | Identificador para obtener el valor de la API key con el segundo comando |
| `TableName` | Para la exportación local (`tools/export_csv.py`) |
| `BucketName` | Para inspección y borrado |

Guarda la URL y la clave y pasa al apartado 7 (prueba).

```bash
export API=<ApiBaseUrl>
export KEY=<valor de la API key>
```

Despliegues posteriores: `sam build && sam deploy`.

---

## 5. Vía B — AWS CLI, paso a paso

Ejecuta todos los bloques **en la misma sesión de terminal**, porque comparten variables. Si cierras la terminal, repite el paso 0 antes de continuar.

### Paso 0. Variables

```bash
export AWS_REGION=eu-west-3
export AWS_DEFAULT_REGION=$AWS_REGION
ACCOUNT_ID=$(aws sts get-caller-identity --query Account --output text)
PROJECT=crowd-counter-data
BUCKET=$PROJECT-$ACCOUNT_ID-$AWS_REGION
TABLE=$PROJECT-captures
ROLE=$PROJECT-lambda-role
FUNCTION=$PROJECT-fn
API_NAME=$PROJECT-api
STAGE=prod
```

El nombre del bucket incluye la cuenta y la región porque debe ser único en todo AWS.

### Paso 1. Bucket S3

```bash
aws s3api create-bucket --bucket $BUCKET \
  --create-bucket-configuration LocationConstraint=$AWS_REGION

aws s3api put-public-access-block --bucket $BUCKET \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true

aws s3api put-bucket-encryption --bucket $BUCKET \
  --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"}}]}'

aws s3api put-bucket-lifecycle-configuration --bucket $BUCKET \
  --lifecycle-configuration '{"Rules":[{"ID":"ExpireExports","Status":"Enabled","Filter":{"Prefix":"exports/"},"Expiration":{"Days":30}}]}'
```

En la región `us-east-1`, quita la opción `--create-bucket-configuration` del primer comando: allí da error.

### Paso 2. Tabla DynamoDB

```bash
aws dynamodb create-table --table-name $TABLE \
  --billing-mode PAY_PER_REQUEST \
  --attribute-definitions AttributeName=captureId,AttributeType=S AttributeName=day,AttributeType=S AttributeName=receivedAt,AttributeType=S \
  --key-schema AttributeName=captureId,KeyType=HASH \
  --global-secondary-indexes '[{"IndexName":"byDay","KeySchema":[{"AttributeName":"day","KeyType":"HASH"},{"AttributeName":"receivedAt","KeyType":"RANGE"}],"Projection":{"ProjectionType":"ALL"}}]'

aws dynamodb wait table-exists --table-name $TABLE
```

### Paso 3. Rol IAM

```bash
cat > trust.json <<JSON
{ "Version": "2012-10-17",
  "Statement": [{ "Effect": "Allow", "Principal": { "Service": "lambda.amazonaws.com" }, "Action": "sts:AssumeRole" }] }
JSON

cat > permisos.json <<JSON
{ "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow", "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::$BUCKET/*" },
    { "Effect": "Allow", "Action": ["dynamodb:PutItem", "dynamodb:GetItem", "dynamodb:Query"],
      "Resource": ["arn:aws:dynamodb:$AWS_REGION:$ACCOUNT_ID:table/$TABLE",
                   "arn:aws:dynamodb:$AWS_REGION:$ACCOUNT_ID:table/$TABLE/index/*"] }
  ] }
JSON

aws iam create-role --role-name $ROLE --assume-role-policy-document file://trust.json
aws iam attach-role-policy --role-name $ROLE \
  --policy-arn arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole
aws iam put-role-policy --role-name $ROLE --policy-name datos --policy-document file://permisos.json
ROLE_ARN=$(aws iam get-role --role-name $ROLE --query Role.Arn --output text)

sleep 10      # el rol tarda unos segundos en estar disponible para Lambda
```

**En cuenta real:** si el paso siguiente responde «The role defined for the function cannot be assumed by Lambda», espera medio minuto y repítelo. Es el retardo de propagación de IAM, que el simulador no reproduce.

### Paso 4. Función Lambda

El código no tiene dependencias externas (la biblioteca de AWS ya viene en el entorno de Python), así que basta con comprimir los dos ficheros.

```bash
(cd src && zip -q ../function.zip app.py core.py)

aws lambda create-function --function-name $FUNCTION \
  --runtime python3.13 --architectures arm64 --handler app.handler \
  --role $ROLE_ARN --zip-file fileb://function.zip \
  --timeout 29 --memory-size 1024 \
  --environment "Variables={TABLE=$TABLE,BUCKET=$BUCKET,URL_TTL=3600}"

aws lambda wait function-active-v2 --function-name $FUNCTION
FUNCTION_ARN=$(aws lambda get-function --function-name $FUNCTION --query Configuration.FunctionArn --output text)
```

Los dos ficheros deben quedar en la raíz del zip, no dentro de una carpeta `src/`.

### Paso 5. API, rutas y permiso de invocación

```bash
API_ID=$(aws apigateway create-rest-api --name $API_NAME \
  --endpoint-configuration types=REGIONAL --query id --output text)
ROOT_ID=$(aws apigateway get-resources --rest-api-id $API_ID --query "items[?path=='/'].id" --output text)
URI=arn:aws:apigateway:$AWS_REGION:lambda:path/2015-03-31/functions/$FUNCTION_ARN/invocations

crear_ruta() {   # $1 = ruta (captures|export)   $2 = metodo (POST|GET)
  local RES_ID
  RES_ID=$(aws apigateway create-resource --rest-api-id $API_ID --parent-id $ROOT_ID \
    --path-part $1 --query id --output text)
  aws apigateway put-method --rest-api-id $API_ID --resource-id $RES_ID \
    --http-method $2 --authorization-type NONE --api-key-required
  aws apigateway put-integration --rest-api-id $API_ID --resource-id $RES_ID \
    --http-method $2 --type AWS_PROXY --integration-http-method POST --uri $URI
  aws lambda add-permission --function-name $FUNCTION --statement-id apigw-$1 \
    --action lambda:InvokeFunction --principal apigateway.amazonaws.com \
    --source-arn "arn:aws:execute-api:$AWS_REGION:$ACCOUNT_ID:$API_ID/*/$2/$1"
}
crear_ruta captures POST
crear_ruta export GET
```

Qué hace cada comando de la función `crear_ruta`:

| Comando | Efecto |
|---|---|
| `create-resource` | Crea la ruta (`/captures` o `/export`). |
| `put-method` | Define el método HTTP y exige API key. |
| `put-integration` | Conecta el método con la función en modo proxy. `--integration-http-method` es siempre `POST`, también para la ruta `GET`: es el método con que API Gateway llama a Lambda. |
| `add-permission` | Autoriza a API Gateway a invocar la función, solo desde esa ruta. |

### Paso 6. Etapa

```bash
aws apigateway create-deployment --rest-api-id $API_ID --stage-name $STAGE
```

Cualquier cambio posterior en rutas, métodos o integraciones no tiene efecto hasta repetir este comando.

### Paso 7. API key y plan de uso

```bash
PLAN_ID=$(aws apigateway create-usage-plan --name $PROJECT-plan \
  --throttle rateLimit=10,burstLimit=20 --quota limit=50000,period=DAY \
  --api-stages apiId=$API_ID,stage=$STAGE --query id --output text)
KEY_ID=$(aws apigateway create-api-key --name $PROJECT-key --enabled --query id --output text)
aws apigateway create-usage-plan-key --usage-plan-id $PLAN_ID --key-id $KEY_ID --key-type API_KEY
```

Una API key que no está asociada a un plan de uso es rechazada con 403.

### Paso 8. Datos para la aplicación

```bash
export API=https://$API_ID.execute-api.$AWS_REGION.amazonaws.com/$STAGE
export KEY=$(aws apigateway get-api-key --api-key $KEY_ID --include-value --query value --output text)
echo "apiBaseUrl = $API"
echo "apiKey     = $KEY"
echo "TableName  = $TABLE"
```

Pasa al apartado 7 (prueba).

---

## 6. Vía C — Consola web

Entra en `https://console.aws.amazon.com` y selecciona la región en la esquina superior derecha **antes de empezar**; no la cambies durante el proceso. Los rótulos se dan en inglés, que es el idioma por defecto de la consola.

Ve anotando estos cuatro datos según los crees:

| Dato | Ejemplo |
|---|---|
| Nombre del bucket | `crowd-counter-data-123456789012-eu-west-1` |
| Nombre de la tabla | `crowd-counter-data-captures` |
| URL de la etapa (Invoke URL) | `https://abc123.execute-api.eu-west-1.amazonaws.com/prod` |
| Valor de la API key | Cadena de 40 caracteres |

### Paso 1. Bucket (servicio S3)

1. **Create bucket**.
2. *Bucket name*: `crowd-counter-data-<tu número de cuenta>-<región>`. Debe ser único en todo AWS.
3. *Block Public Access settings*: deja marcado **Block all public access**.
4. *Default encryption*: **SSE-S3**.
5. **Create bucket**.
6. Abre el bucket, pestaña **Management** → **Create lifecycle rule**:

| Campo | Valor |
|---|---|
| Rule name | `ExpireExports` |
| Rule scope | Limitar con un filtro; *Prefix*: `exports/` |
| Lifecycle rule actions | **Expire current versions of objects** |
| Days after object creation | `30` |

### Paso 2. Tabla (servicio DynamoDB)

1. **Tables** → **Create table**.

| Campo | Valor |
|---|---|
| Table name | `crowd-counter-data-captures` |
| Partition key | `captureId`, tipo **String** |
| Sort key | Vacío |
| Table settings | **Customize settings** |
| Capacity mode | **On-demand** |

2. En *Secondary indexes*, **Create global index**:

| Campo | Valor |
|---|---|
| Partition key | `day`, tipo **String** |
| Sort key | `receivedAt`, tipo **String** |
| Index name | `byDay` |
| Attribute projections | **All** |

3. **Create table** y espera a que el estado sea *Active*.

Los nombres distinguen mayúsculas de minúsculas: `captureId`, `receivedAt` y `byDay` deben escribirse exactamente así.

### Paso 3. Función (servicio Lambda)

Desde la consola es más sencillo crear la función primero y dejar que genere su rol; los permisos se añaden en el paso 4.

1. **Create function** → **Author from scratch**.

| Campo | Valor |
|---|---|
| Function name | `crowd-counter-data-fn` |
| Runtime | **Python 3.13** |
| Architecture | **arm64** |
| Execution role | **Create a new role with basic Lambda permissions** |

2. **Create function**.
3. **Código.** En tu ordenador, crea `function.zip` con `app.py` y `core.py` (los dos ficheros de `crowd-counter-data/src/`) en la raíz del zip, sin carpeta intermedia. En la pestaña **Code**: **Upload from** → **.zip file** → selecciona el zip → **Save**.
4. **Controlador.** En **Code** → *Runtime settings* → **Edit**: *Handler* = `app.handler`. La consola pone por defecto `lambda_function.lambda_handler`; **si no lo cambias, la función falla** con un error de importación.
5. **Tiempo y memoria.** Pestaña **Configuration** → **General configuration** → **Edit**: *Memory* = `1024` MB, *Timeout* = `0` min `29` s.
6. **Variables de entorno.** **Configuration** → **Environment variables** → **Edit**:

| Key | Value |
|---|---|
| `TABLE` | El nombre de la tabla del paso 2 |
| `BUCKET` | El nombre del bucket del paso 1 |
| `URL_TTL` | `3600` |

### Paso 4. Permisos del rol (servicio IAM, desde Lambda)

1. En la función: **Configuration** → **Permissions** → pulsa el nombre del rol (*Role name*). Se abre IAM.
2. **Add permissions** → **Create inline policy** → pestaña **JSON**.
3. Pega esta política, sustituyendo `BUCKET`, `REGION`, `CUENTA` y `TABLA` por tus valores:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow",
      "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::BUCKET/*" },
    { "Effect": "Allow",
      "Action": ["dynamodb:PutItem", "dynamodb:GetItem", "dynamodb:Query"],
      "Resource": ["arn:aws:dynamodb:REGION:CUENTA:table/TABLA",
                   "arn:aws:dynamodb:REGION:CUENTA:table/TABLA/index/*"] }
  ]
}
```

4. **Next** → *Policy name*: `datos` → **Create policy**.

El rol debe quedar con dos políticas: la básica de Lambda (creada sola en el paso 3) y `datos`.

### Paso 5. API y rutas (servicio API Gateway)

1. **Create API** → en **REST API** (no «REST API Private» ni «HTTP API») pulsa **Build**.

| Campo | Valor |
|---|---|
| Tipo | **New API** |
| API name | `crowd-counter-data-api` |
| API endpoint type | **Regional** |

2. **Create API**.
3. **Ruta `/captures`.** Con `/` seleccionado: **Create resource** → *Resource name*: `captures` → **Create resource**.
4. Con `/captures` seleccionado: **Create method**:

| Campo | Valor |
|---|---|
| Method type | **POST** |
| Integration type | **Lambda function** |
| Lambda proxy integration | **Activado** |
| Lambda function | `crowd-counter-data-fn` (comprueba la región) |
| Method request settings → API key required | **Activado** |

5. **Create method**. La consola añade sola el permiso de invocación a la función (pieza 6).
6. **Ruta `/export`.** Vuelve a seleccionar `/` y repite los puntos 3 a 5 con *Resource name* `export` y *Method type* **GET**.

Comprueba que las dos rutas cuelgan directamente de `/` y no una de otra.

### Paso 6. Etapa

1. **Deploy API**.
2. *Stage*: **New stage** → *Stage name*: `prod` → **Deploy**.
3. Anota la **Invoke URL** que aparece en la página de la etapa. Es el `apiBaseUrl`.

Cualquier cambio posterior en el API exige volver a pulsar **Deploy API**.

### Paso 7. API key y plan de uso

1. Menú lateral **API keys** → **Create API key** → *Name*: `crowd-counter-data-key`, generación automática → **Save**. Muestra el valor y anótalo.
2. Menú lateral **Usage plans** → **Create usage plan**:

| Campo | Valor |
|---|---|
| Name | `crowd-counter-data-plan` |
| Throttling → Rate | `10` peticiones por segundo |
| Throttling → Burst | `20` |
| Quota | `50000` peticiones por **Day** |

3. Abre el plan → pestaña **Associated stages** → **Add stage**: API `crowd-counter-data-api`, etapa `prod`.
4. Pestaña **Associated API keys** → **Add API key** → selecciona `crowd-counter-data-key`.

Los puntos 3 y 4 son imprescindibles: sin ellos la clave existe pero todas las llamadas devuelven 403.

### Paso 8. Prueba rápida desde la consola (opcional)

En API Gateway, selecciona el método `GET` de `/export` → pestaña **Test** → *Query strings*: `from=2026-12-01&to=2026-12-01` → **Test**. Debe responder con estado 200 y `"rows": 0`. Esta prueba no pasa por la API key; la prueba completa es la del apartado 7.

---

## 7. Prueba del despliegue

Válida para las tres vías. Necesitas la URL y la clave:

```bash
export API=https://<id>.execute-api.<región>.amazonaws.com/prod
export KEY=<valor de la API key>
```

### 7.1 Recepción

```bash
curl -s -X POST "$API/captures" \
  -H "x-api-key: $KEY" -H "Content-Type: application/json" \
  -d @events/sample_capture.json
```

Respuesta esperada (código 201):

```json
{ "captureId": "muestra-0001", "duplicate": false, "personCount": 3, "realCount": 4,
  "countError": { "signedError": -1, "absError": 1, "relError": 0.25 },
  "baselineError": { "signedError": -3, "absError": 3, "relError": 0.75 } }
```

Repite el mismo comando: ahora debe devolver código 200 y `"duplicate": true`.

### 7.2 Exportación

```bash
HOY=$(date -u +%F)
curl -s "$API/export?from=$HOY&to=$HOY" -H "x-api-key: $KEY"
```

Debe devolver `"rows": 1`, dos enlaces (`csvUrl`, `summaryCsvUrl`) y el resumen. Abre `csvUrl` en el navegador para descargar el fichero.

### 7.3 Control de acceso

```bash
curl -s -o /dev/null -w "%{http_code}\n" "$API/export?from=$HOY&to=$HOY"      # sin clave: 403
```

### 7.4 Comprobación de lo almacenado

| Dónde | Qué debe haber |
|---|---|
| S3, prefijo `images/viture-ultra-01/` | `muestra-0001.jpg` y `muestra-0001_pre.jpg` |
| S3, prefijo `exports/` | Dos CSV |
| DynamoDB, tabla de capturas | Un elemento con `captureId = muestra-0001` |

### 7.5 Conectar la aplicación

En Unity, en `CrowdCounterConfig.asset` o en el panel **Servicio AWS**:

| Campo | Valor |
|---|---|
| Api Base Url | La URL de la etapa, sin barra final |
| Capture Path | `/captures` |
| Api Key | El valor de la clave |

---

## 8. Solución de problemas

| Síntoma | Causa probable | Solución |
|---|---|---|
| 403 `Forbidden` | Falta la cabecera `x-api-key`, la clave no está asociada al plan de uso, o el plan no está asociado a la etapa. | Revisa el paso 7 de tu vía. Tras asociarla, puede tardar un minuto en funcionar. |
| 403 `Missing Authentication Token` | La URL o el método no existen: falta `/prod`, la ruta está mal escrita o el API no se ha desplegado. | Comprueba la URL y repite el despliegue de la etapa. |
| 502 `Internal server error` | La función ha fallado. Lo más habitual: controlador distinto de `app.handler`, o zip con los ficheros dentro de una carpeta. | Mira el registro (comando al final de la tabla). |
| 500 con `AccessDenied` en el registro | Faltan permisos del rol sobre el bucket o la tabla, o el nombre en la política no coincide. | Revisa la política `datos`. |
| 500 con `ResourceNotFoundException` | La variable `TABLE` no coincide con el nombre de la tabla, o estás en otra región. | Corrige la variable de entorno. |
| 500 con `ValidationException` al exportar | El índice no se llama `byDay` o sus claves no son `day` y `receivedAt`. | Crea el índice con esos nombres exactos. |
| 500 «Execution failed due to configuration error: Invalid permissions on Lambda function» | Falta el permiso de invocación (pieza 6). | Vía B: repite `add-permission`. Vía C: edita la integración y vuelve a guardarla. |
| 504 o `Endpoint request timed out` al exportar | El intervalo es demasiado grande para 29 s. | Reduce el intervalo o usa `tools/export_csv.py`. |
| 413 | Imagen de más de 4 MB, o petición de más de 6 MB. | Reduce `maxImageWidth` o la calidad en la aplicación. |
| Los cambios en el API no surten efecto | No se ha vuelto a desplegar la etapa. | Vía B: `create-deployment`. Vía C: **Deploy API**. |

Ver el registro de la función:

```bash
aws logs tail /aws/lambda/crowd-counter-data-fn --since 10m        # vía A: sam logs --stack-name crowd-counter-data
```

En la consola: Lambda → la función → **Monitor** → **View CloudWatch logs**.

---

## 9. Actualización

| Qué cambia | Vía A | Vía B | Vía C |
|---|---|---|---|
| Código de la función | `sam build && sam deploy` | Bloque siguiente | Lambda → **Code** → **Upload from** → .zip |
| Configuración de la función | Editar `template.yaml` y desplegar | `aws lambda update-function-configuration` | Lambda → **Configuration** |
| Rutas del API | Editar `template.yaml` y desplegar | Cambiar y repetir `create-deployment` | Cambiar y **Deploy API** |

```bash
(cd src && zip -q ../function.zip app.py core.py)
aws lambda update-function-code --function-name $FUNCTION --zip-file fileb://function.zip
```

---

## 10. Eliminación

Borra todas las capturas e imágenes. No se puede deshacer.

### Vía A

```bash
aws s3 rm s3://<BucketName> --recursive
sam delete --stack-name crowd-counter-data
aws dynamodb delete-table --table-name <TableName>     # la plantilla conserva la tabla a propósito
```

### Vía B

Con las variables del paso 0 y los identificadores `API_ID`, `PLAN_ID` y `KEY_ID` de la sesión de creación. Si ya no los tienes, recupéralos con `aws apigateway get-rest-apis`, `get-usage-plans` y `get-api-keys`.

```bash
aws apigateway delete-usage-plan-key --usage-plan-id $PLAN_ID --key-id $KEY_ID
aws apigateway update-usage-plan --usage-plan-id $PLAN_ID \
  --patch-operations op=remove,path=/apiStages,value=$API_ID:$STAGE
aws apigateway delete-usage-plan --usage-plan-id $PLAN_ID
aws apigateway delete-api-key --api-key $KEY_ID
aws apigateway delete-rest-api --rest-api-id $API_ID
aws lambda delete-function --function-name $FUNCTION
aws iam delete-role-policy --role-name $ROLE --policy-name datos
aws iam detach-role-policy --role-name $ROLE \
  --policy-arn arn:aws:iam::aws:policy/service-role/AWSLambdaBasicExecutionRole
aws iam delete-role --role-name $ROLE
aws logs delete-log-group --log-group-name /aws/lambda/$FUNCTION || true
aws s3 rm s3://$BUCKET --recursive
aws s3api delete-bucket --bucket $BUCKET
aws dynamodb delete-table --table-name $TABLE
```

### Vía C

En este orden, para evitar errores de dependencia:

| Orden | Servicio | Qué borrar |
|---|---|---|
| 1 | API Gateway | El plan de uso, la API key y el API |
| 2 | Lambda | La función |
| 3 | IAM → Roles | El rol `crowd-counter-data-fn-role-…` |
| 4 | CloudWatch → Log groups | `/aws/lambda/crowd-counter-data-fn` |
| 5 | S3 | **Empty** y después **Delete** sobre el bucket |
| 6 | DynamoDB | La tabla |

---

## 11. Coste y seguridad

**Coste.** Todas las piezas son de pago por uso y ninguna tiene coste fijo: sin peticiones, solo se paga el almacenamiento ocupado en S3 y DynamoDB. Para una campaña de pruebas el importe esperable es muy bajo, pero no lo he calculado; consulta la calculadora de precios de AWS con tu volumen y revisa la facturación tras los primeros días.

**Seguridad.**

| Aspecto | Estado | Para producción |
|---|---|---|
| Acceso al API | API key con límite de uso. Identifica y limita; no es autenticación fuerte. | Autorizador con IAM o Cognito. |
| Clave en la aplicación | Se guarda en claro en la configuración. | Rotarla periódicamente; una clave por dispositivo. |
| Imágenes | Bucket privado y cifrado; descarga solo por URL temporal. | Definir caducidad de `images/`: en esta versión no caducan. |
| Datos personales | Las imágenes pueden mostrar personas identificables. | Revisar base legal, retención e información a los afectados (RGPD). |
| Registro | El registro de la función se conserva indefinidamente por defecto. | Fijar una retención en el grupo de registros. |

---

## Lista de verificación final

- [ ] Bucket privado, cifrado y con la regla `exports/` a 30 días.
- [ ] Tabla con clave `captureId` e índice `byDay` (`day`, `receivedAt`).
- [ ] Rol con la política básica de Lambda y la política `datos`.
- [ ] Función en Python 3.13, controlador `app.handler`, 29 s, 1024 MB y tres variables de entorno.
- [ ] Rutas `POST /captures` y `GET /export`, con integración proxy y API key obligatoria.
- [ ] Etapa `prod` desplegada.
- [ ] API key asociada al plan de uso, y plan asociado a la etapa.
- [ ] `curl` de recepción devuelve 201; repetido, 200 con `duplicate: true`.
- [ ] `curl` de exportación devuelve `rows: 1` y el CSV se descarga.
- [ ] Sin clave, el API responde 403.
- [ ] URL y clave configuradas en la aplicación.
