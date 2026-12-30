# Crowd Counter

Aplicación de conteo de personas para gafas de realidad aumentada VITURE (Luma Ultra) y Android, con inferencia en el propio dispositivo, un backend en AWS que recibe y exporta las capturas, y un panel web para validarlas.

El repositorio incluye también el estudio que compara el comportamiento de los modelos en el dispositivo real frente al simulador de PC.

## Componentes

```mermaid
flowchart LR
    APP["Aplicación Unity<br/>gafas VITURE · Android · simulador"]
    API["Backend AWS<br/>API Gateway · Lambda · S3 · DynamoDB"]
    DASH["Panel de validación<br/>dashboard/index.html"]
    NB["Estudio de resultados<br/>notebook Jupyter"]

    APP -->|"POST /captures"| API
    DASH -->|"consulta y corrección del valor real"| API
    API -->|"GET /export · CSV"| NB
```

| Carpeta | Contenido |
|---|---|
| `CrowdCounter/` | Proyecto Unity de la aplicación (escenas, scripts C#, modelos ONNX). |
| `crowd-counter-data/` | Backend de datos en AWS: plantilla SAM, scripts de AWS CLI, políticas IAM y código de la función Lambda. |
| `dashboard/` | Panel de validación: una sola página HTML que se conecta al API. |
| `manuales/` | Manual de despliegue del backend en AWS. |
| `estudioresultados/` | Notebook de análisis y fichero de datos del estudio dispositivo frente a simulador. |
| `images/` | Imágenes de prueba (calle, parque, plaza, mercadillo, manifestación) usadas en las campañas. |

## Aplicación Unity (`CrowdCounter/`)

- **Unity** 6000.6.8f1, con Universal Render Pipeline.
- **Inferencia en el dispositivo** con Unity Inference Engine (`com.unity.ai.inference` 2.6.1). No se envían imágenes a ningún servicio para detectar.
- **Gafas** mediante el VITURE XR SDK, incluido como paquete local en `Packages/com.viture.xr`.

### Modelos

Están en `Assets/CrowdCounter/Models/` y se eligen desde el HUD.

| Modelo | Fichero | Uso |
|---|---|---|
| YOLO26n | `yolo26n.onnx` | Obligatorio y modelo por defecto. Detecta la clase `person`. |
| EdgeSAM | `edge_sam_3x_encoder.onnx`, `edge_sam_3x_decoder.onnx` | Opcional. Segmenta y cuenta los segmentos con forma de persona. |

### Escenas

| Escena | Función |
|---|---|
| `00_Bootstrap` | Carga la configuración y abre la escena de gafas o la de simulación según el dispositivo. |
| `01_ARCounter` | Conteo con la cámara RGB de las gafas. |
| `02_Simulation` | Simulador en el Editor: un mundo 3D con cuadros de imágenes de personas cuyo valor real se conoce. |

### Código (`Assets/CrowdCounter/Scripts/`)

| Carpeta | Responsabilidad |
|---|---|
| `Camera/` | Origen de imagen: cámara de las gafas, webcam o cámara Android. |
| `Detection/` | Contadores YOLO26n y EdgeSAM, decodificación y posproceso. |
| `Preprocess/` | Pipeline de realce de contraste `cc-contrast-v1` (reducción de ruido, gamma, CLAHE y enfoque) en C# puro, sin OpenCV. |
| `Net/` | Cliente del API y formato de la captura enviada. |
| `Telemetry/` | Tiempos por etapa, memoria y uso de CPU. |
| `Simulation/` | Cámara simulada, movimiento con teclado y cuadros con valor real. |
| `UI/` | HUD, selector de modelo, panel de ajustes y entrada por rayo de mano o trackpad. |
| `Config/` | Parámetros de la aplicación y su carga. |

### Puesta en marcha

1. Abre `CrowdCounter/` con Unity 6000.6.8f1. La carpeta `Library/` no está en el repositorio: Unity la regenera al abrir el proyecto.
2. Comprueba que los modelos están en `Assets/CrowdCounter/Models/` y ejecuta el menú **CrowdCounter > Generar escenas**.
3. Indica la URL del API y la API key. Puedes hacerlo en `Assets/CrowdCounter/Resources/CrowdCounterConfig.asset` o, sin recompilar, en el panel de ajustes del HUD.
4. Para probar sin gafas, ejecuta la escena `00_Bootstrap` en el Editor: abre el simulador.
5. Para el dispositivo, compila con el perfil de Android.

El repositorio trae marcadores en lugar de la URL y la clave. No subas los valores reales: el repositorio es público.

Los APK no se versionan (`.gitignore` excluye `*.apk` y `*.aab`); se publican en GitHub Releases.

## Backend de datos (`crowd-counter-data/`)

API REST protegida con API key y plan de uso, con dos rutas:

| Ruta | Función |
|---|---|
| `POST /captures` | Recibe una captura, calcula el error de conteo, guarda las imágenes en S3 y el registro en DynamoDB. |
| `GET /export` | Exporta las capturas de un rango de fechas a CSV y devuelve los enlaces de descarga. |

La función Lambda usa Python 3.13 sobre arm64. La región configurada por defecto es `eu-west-3`.

Hay tres vías de despliegue, que producen el mismo resultado:

| Vía | Comando |
|---|---|
| A. SAM (recomendada) | `sam build && sam deploy --guided` |
| B. AWS CLI | `bash cli/desplegar.sh` |
| C. Consola web | Paso a paso en el manual |

Detalle en [`crowd-counter-data/LEEME.md`](crowd-counter-data/LEEME.md) y en [`manuales/MANUAL_DESPLIEGUE_AWS.md`](manuales/MANUAL_DESPLIEGUE_AWS.md), que incluye diagramas, configuración de referencia, prueba, solución de problemas y eliminación.

## Panel de validación (`dashboard/`)

Abre `dashboard/index.html` en el navegador e introduce la URL y la API key del despliegue; se guardan solo en ese navegador. Permite:

- listar las capturas por fechas y filtros,
- ver la imagen de cada captura,
- comparar el valor detectado con el valor real,
- corregir el valor real de una captura.

## Estudio de resultados (`estudioresultados/`)

`analisis_crowd_counter_movil_vs_simulador.ipynb` analiza `crowd-counter_2026-12-04_2026-12-08.csv`: 68 capturas, de las que 64 son válidas, tomadas con las mismas imágenes en el simulador de PC y en el dispositivo Android, con los dos modelos.

Conclusiones del notebook:

| Pregunta | Resultado |
|---|---|
| ¿Cambia la precisión entre plataformas? | No se detecta diferencia, aunque la equivalencia tampoco queda demostrada. |
| ¿Cambia la precisión entre YOLO26n y EdgeSAM? | No se detecta diferencia. |
| ¿Reduce el error el preprocesado `cc-contrast-v1`? | No se detecta reducción. |
| ¿Cambian tiempos y recursos? | El tiempo total es mayor en el dispositivo: unas 5 veces con YOLO26n y unas 19 con EdgeSAM. |

| Grupo | Error absoluto medio (personas) | Tiempo total medio (ms) |
|---|---|---|
| Simulador · YOLO26n | 7,12 | 143 |
| Simulador · EdgeSAM | 7,88 | 1.133 |
| Dispositivo · YOLO26n | 7,81 | 774 |
| Dispositivo · EdgeSAM | 8,80 | 21.014 |

En las imágenes con más de 20 personas los dos modelos cuentan muy por debajo del valor real: el máximo detectado en todo el experimento es 12.
