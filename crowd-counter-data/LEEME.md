# Plantillas de despliegue en AWS — Crowd Counter Data


| Vía | Qué usar de este paquete | Comando |
|---|---|---|
| A. SAM (recomendada) | `template.yaml`, `samconfig.toml`, `src/` | `sam build && sam deploy --guided` |
| B. AWS CLI | `cli/`, `iam/`, `src/` | `bash cli/desplegar.sh` |
| C. Consola web | `iam/` (para copiar y pegar), `src/` | Apartado 6 del manual |

El detalle de cada paso está en `MANUAL_DESPLIEGUE_AWS.md`.

## Contenido

| Ruta | Qué es |
|---|---|
| `template.yaml` | Plantilla SAM/CloudFormation con conjunto de componentes: API con API key y plan de uso, función, bucket y tabla. |
| `samconfig.toml` | Valores por defecto de `sam deploy` (nombre de la pila, región `eu-south-3`). |
| `cli/variables.sh` | Región y nombres de los recursos. Edítalo para cambiarlos. |
| `cli/desplegar.sh` | Crea las ocho piezas en orden e imprime la URL, la API key, la tabla y el bucket. |
| `cli/actualizar.sh` | Vuelve a subir el código de `src/` a la función. |
| `cli/eliminar.sh` | Borra todo, datos incluidos. Exige `--confirmar`. |
| `iam/trust-policy.json` | Política de confianza del rol (lo asume Lambda). |
| `iam/permisos.template.json` | Permisos del rol sobre el bucket y la tabla. Sustituye `BUCKET`, `REGION`, `CUENTA` y `TABLA`; los scripts son automaticos. |
| `src/` | Código de la función (`app.py`, `core.py`). |
| `events/sample_capture.json` | Captura de ejemplo para probar el despliegue. |
| `MANUAL_DESPLIEGUE_AWS.md` | Manual completo: diagramas, configuración de referencia, las tres vías, prueba, solución de problemas y eliminación. |

## Uso de los scripts (vía B)

Requiere Bash, AWS CLI v2 con credenciales y `zip`. En Windows usa Git Bash, WSL o AWS CloudShell.

```bash
bash cli/desplegar.sh              # crea todo
bash cli/actualizar.sh             # tras cambiar src/
bash cli/eliminar.sh --confirmar   # borra todo, datos incluidos
```

`desplegar.sh` guarda los identificadores del API, del plan y de la clave en `.despliegue.env`, que `eliminar.sh` necesita. No borres ese fichero. Si el despliegue falla a medias, ejecuta `eliminar.sh --confirmar` antes de reintentar: intenta borrar cada pieza y avisa de las que no encuentra.

Para otra región: `AWS_REGION=eu-south-3 bash cli/desplegar.sh` (y la misma variable en los otros dos scripts).

## Prueba

```bash
export API=<apiBaseUrl> KEY=<apiKey>
curl -s -X POST "$API/captures" -H "x-api-key: $KEY" -H "Content-Type: application/json" \
     -d @events/sample_capture.json
```

Debe responder con código 201 y el error de conteo.

## Estado

| Parte | Comprobación |
|---|---|
| `cli/*.sh` | Ejecutados (desplegar, actualizar, eliminar) contra un AWS simulado. No ejecutados en una cuenta real. |
| `template.yaml` | Validada con `cfn-lint`. No desplegada. |
| `src/` | Prueba de extremo a extremo superada con AWS simulado. |


