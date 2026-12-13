"""
Logica comun: validacion de la captura, error de conteo, aplanado a CSV y resumen de ajuste.
No depende de AWS: la usan la Lambda y la herramienta local de exportacion.
"""
import base64
import binascii
import csv
import io
import json
import math
import re
from datetime import date, timedelta
from decimal import Decimal

ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
KEY_RE = re.compile(r"^[A-Za-z0-9_]{1,48}$")
DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
MAX_IMAGE_BYTES = 4 * 1024 * 1024
MAX_DETECTIONS = 300
FREE_BLOCKS = ("metrics", "preprocessing", "environment")
GT_METHODS = ("voice", "manual", "simulation", "none")


class ValidationError(Exception):
    def __init__(self, message: str, status: int = 400):
        super().__init__(message)
        self.status = status


# --------------------------------------------------------------------------- numeros

def to_decimal(value, digits: int = 6) -> Decimal:
    v = float(value)
    if math.isnan(v) or math.isinf(v):
        raise ValueError("numero no finito")
    return Decimal(str(round(v, digits)))


def to_plain(obj):
    """Decimal -> int/float, para JSON y para los calculos del resumen."""
    if isinstance(obj, Decimal):
        return int(obj) if obj == obj.to_integral_value() else float(obj)
    if isinstance(obj, dict):
        return {k: to_plain(v) for k, v in obj.items()}
    if isinstance(obj, (list, tuple)):
        return [to_plain(v) for v in obj]
    return obj


def _unit(v) -> Decimal:
    return to_decimal(min(1.0, max(0.0, float(v))), 4)


def _sanitize(value, depth: int = 0):
    """Limpia un bloque libre: solo tipos simples, con profundidad y tamano acotados."""
    if value is None or isinstance(value, bool):
        return value
    if isinstance(value, int):
        if abs(value) > 10**15:
            raise ValidationError("entero fuera de rango")
        return value
    if isinstance(value, float):
        try:
            return to_decimal(value)
        except ValueError:
            return None
    if isinstance(value, str):
        return value[:200]
    if depth >= 3 or not isinstance(value, dict) or len(value) > 40:
        raise ValidationError("bloque de datos no valido")
    out = {}
    for k, v in value.items():
        if not isinstance(k, str) or not KEY_RE.match(k):
            raise ValidationError(f"clave no valida: {k!r}")
        out[k] = _sanitize(v, depth + 1)
    return out


# --------------------------------------------------------------------------- validacion

def _decode_image(b64, field: str) -> tuple[bytes, str]:
    try:
        image = base64.b64decode(b64 or "", validate=True)
    except (binascii.Error, ValueError):
        raise ValidationError(f"{field} no valido")
    if image[:3] == b"\xff\xd8\xff":
        ext = "jpg"
    elif image[:8] == b"\x89PNG\r\n\x1a\n":
        ext = "png"
    else:
        raise ValidationError(f"{field} debe ser JPEG o PNG")
    if len(image) > MAX_IMAGE_BYTES:
        raise ValidationError(f"{field}: imagen demasiado grande", 413)
    return image, ext


def _detections(value) -> list:
    if not isinstance(value, list) or len(value) > MAX_DETECTIONS:
        raise ValidationError("detections no valido (maximo 300)")
    try:
        return [{k: _unit(d[k]) for k in ("x", "y", "w", "h", "confidence")} for d in value]
    except (KeyError, TypeError, ValueError):
        raise ValidationError("formato de detecciones no valido")


def count_error(predicted: int, ground_truth) -> dict | None:
    """Error entre lo detectado y el valor real. None si no hay valor real."""
    if ground_truth is None:
        return None
    signed = int(predicted) - int(ground_truth)
    return {
        "signedError": signed,                       # > 0: el modelo cuenta de mas
        "absError": abs(signed),
        "relError": to_decimal(abs(signed) / ground_truth) if ground_truth > 0 else None,
    }


def parse_capture(raw_body: str) -> tuple[dict, dict]:
    """Devuelve (captura validada, imagenes {"raw": (bytes, ext), "processed": (bytes, ext) | None})."""
    try:
        data = json.loads(raw_body)
    except ValueError as e:
        raise ValidationError(f"JSON no valido: {e}")
    if not isinstance(data, dict):
        raise ValidationError("el cuerpo debe ser un objeto JSON")

    device_id, capture_id = str(data.get("deviceId", "")), str(data.get("captureId", ""))
    if not ID_RE.match(device_id):
        raise ValidationError("deviceId no valido (letras, numeros, - y _; max. 64)")
    if not ID_RE.match(capture_id):
        raise ValidationError("captureId no valido")

    images = {"raw": _decode_image(data.get("imageBase64"), "imageBase64"), "processed": None}
    if data.get("processedImageBase64"):
        images["processed"] = _decode_image(data["processedImageBase64"], "processedImageBase64")

    detections = _detections(data.get("detections") or [])
    try:
        capture = {
            "schemaVersion": str(data.get("schemaVersion", "1.0"))[:8],
            "captureId": capture_id, "deviceId": device_id,
            "deviceTimestamp": str(data.get("timestamp", ""))[:40],
            "model": str(data.get("model", "desconocido"))[:80] or "desconocido",
            "confidenceThreshold": _unit(data.get("confidenceThreshold", 0)),
            "imageWidth": max(0, min(10000, int(data.get("imageWidth", 0)))),
            "imageHeight": max(0, min(10000, int(data.get("imageHeight", 0)))),
            "personCount": len(detections),          # siempre el numero de cajas recibidas
            "detections": detections,
        }
    except (TypeError, ValueError):
        raise ValidationError("campos numericos no validos")

    baseline = data.get("baseline")
    if baseline is not None:
        if not isinstance(baseline, dict):
            raise ValidationError("baseline debe ser un objeto")
        dets = _detections(baseline.get("detections") or [])
        capture["baseline"] = {"personCount": len(dets), "detections": dets}

    for block in FREE_BLOCKS:
        if data.get(block) is None:
            continue
        if not isinstance(data[block], dict):
            raise ValidationError(f"{block} debe ser un objeto")
        capture[block] = _sanitize(data[block])

    gt = data.get("groundTruth")
    gt_value = None
    if gt is not None:
        if not isinstance(gt, dict):
            raise ValidationError("groundTruth debe ser un objeto")
        method = gt.get("method", "none")
        gt_value = gt.get("value")
        if method not in GT_METHODS:
            raise ValidationError("groundTruth.method debe ser voice, manual, simulation o none")
        if gt_value is not None and (isinstance(gt_value, bool) or not isinstance(gt_value, int)
                                     or not 0 <= gt_value <= 9999):
            raise ValidationError("groundTruth.value debe ser un entero entre 0 y 9999")
        if method == "none":
            gt_value = None
        capture["groundTruth"] = {"value": gt_value, "method": method}

    # Medidas de ajuste: error entre deteccion y valor real, con y sin preproceso
    error = count_error(capture["personCount"], gt_value)
    if error:
        capture["countError"] = error
    if "baseline" in capture:
        base_error = count_error(capture["baseline"]["personCount"], gt_value)
        if base_error:
            capture["baselineError"] = base_error
    return capture, images


# --------------------------------------------------------------------------- filtros

MODEL_FILTERS = ("yolo26", "edgesam")
ENV_FILTERS = ("simulation", "real")


def capture_environment(record: dict) -> str:
    """'simulation', 'real' o 'unknown'. Manda el prefijo del modelo (SI-/RE-); si no lo hay, environment.kind."""
    model = str(record.get("model", "")).upper()
    if model.startswith("SI-"):
        return "simulation"
    if model.startswith("RE-"):
        return "real"
    kind = (record.get("environment") or {}).get("kind")
    if kind == "simulation":
        return "simulation"
    return "real" if kind == "device" else "unknown"


def capture_model(record: dict) -> str:
    """Modelo sin el prefijo de entorno y en minusculas: 'yolo26n', 'edgesam'..."""
    model = str(record.get("model", ""))
    if model[:3].upper() in ("SI-", "RE-"):
        model = model[3:]
    return model.lower()


def matches(record: dict, model: str | None, environment: str | None) -> bool:
    if model and not capture_model(record).startswith(model):
        return False
    if environment and capture_environment(record) != environment:
        return False
    return True


def parse_filters(q: dict) -> tuple[str | None, str | None]:
    """Lee model y environment de la consulta. Vacio o 'all' = sin filtro. Lanza ValueError."""
    model = (q.get("model") or "all").lower()
    environment = (q.get("environment") or "all").lower()
    if model not in MODEL_FILTERS + ("all",):
        raise ValueError("model debe ser yolo26, edgesam o all")
    if environment not in ENV_FILTERS + ("all",):
        raise ValueError("environment debe ser simulation, real o all")
    return (None if model == "all" else model), (None if environment == "all" else environment)


def corrected_ground_truth(record: dict, value: int, when: str) -> dict:
    """Nuevo bloque groundTruth tras una correccion manual. Conserva el valor original."""
    old = record.get("groundTruth") or {}
    gt = {"value": value, "method": "corrected", "correctedAt": when}
    if "originalValue" in old or "originalMethod" in old:          # ya se habia corregido antes
        gt["originalValue"] = old.get("originalValue")
        gt["originalMethod"] = old.get("originalMethod", "none")
    else:
        gt["originalValue"] = old.get("value")
        gt["originalMethod"] = old.get("method", "none")
    return gt


# --------------------------------------------------------------------------- CSV

# (columna, ruta en el registro). El orden es el esquema del fichero.
COLUMNS = [
    ("captureId", "captureId"), ("deviceId", "deviceId"), ("receivedAt", "receivedAt"),
    ("environment", "environment.kind"), ("platform", "environment.platform"),
    ("model", "model"), ("confidenceThreshold", "confidenceThreshold"),
    # resultado y ajuste
    ("personCount", "personCount"), ("realCount", "groundTruth.value"), ("realCountMethod", "groundTruth.method"),
    ("realCountOriginal", "groundTruth.originalValue"), ("realCountCorrectedAt", "groundTruth.correctedAt"),
    ("signedError", "countError.signedError"), ("absError", "countError.absError"), ("relError", "countError.relError"),
    ("baseline_personCount", "baseline.personCount"),
    ("baseline_signedError", "baselineError.signedError"), ("baseline_absError", "baselineError.absError"),
    # metricas de proceso
    ("pipelineMs", "metrics.pipelineMs"), ("modelMs", "metrics.modelMs"), ("detectionMs", "metrics.detectionMs"),
    ("totalMs", "metrics.totalMs"), ("baselineModelMs", "metrics.baselineModelMs"),
    ("memoryUsedBytes", "metrics.memoryUsedBytes"), ("memoryTotalBytes", "metrics.memoryTotalBytes"),
    ("memoryUsedPct", "metrics.memoryUsedPct"),
    ("cpuUsedPct", "metrics.cpuUsedPct"), ("cpuCores", "metrics.cpuCores"),
    # preproceso
    ("pre_applied", "preprocessing.applied"), ("pre_pipelineId", "preprocessing.pipelineId"),
    ("pre_gamma", "preprocessing.gamma"),
    ("pre_in_mean", "preprocessing.inputStats.mean"), ("pre_in_std", "preprocessing.inputStats.std"),
    ("pre_out_mean", "preprocessing.outputStats.mean"), ("pre_out_std", "preprocessing.outputStats.std"),
    # imagenes
    ("imageWidth", "imageWidth"), ("imageHeight", "imageHeight"),
    ("imageKey", "imageKey"), ("processedImageKey", "processedImageKey"),
]
METRIC_FIELDS = ("pipelineMs", "modelMs", "detectionMs", "totalMs", "memoryUsedBytes", "memoryUsedPct", "cpuUsedPct")
DELIMITERS = {",": ",", ";": ";", "tab": "\t"}
_FORMULA = re.compile(r"^[=+\-@\t\r]")


def _get(record: dict, path: str):
    cur = record
    for part in path.split("."):
        if not isinstance(cur, dict):
            return None
        cur = cur.get(part)
    return cur


def _fmt(value, decimal_comma: bool) -> str:
    if value is None or isinstance(value, (dict, list)):
        return ""
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (Decimal, float)):
        d = Decimal(str(value))
        if d == d.to_integral_value():
            return str(int(d))
        s = format(d.normalize(), "f")
        return s.replace(".", ",") if decimal_comma else s
    if isinstance(value, int):
        return str(value)
    s = str(value).replace("\r", " ").replace("\n", " ")
    return "'" + s if _FORMULA.match(s) else s        # que la hoja de calculo no lo ejecute como formula


def days_between(first: str, last: str) -> list[str]:
    if not DATE_RE.match(first or "") or not DATE_RE.match(last or ""):
        raise ValueError("from y to son obligatorios, con formato AAAA-MM-DD (dias UTC)")
    a, b = date.fromisoformat(first), date.fromisoformat(last)
    if b < a:
        raise ValueError("'to' es anterior a 'from'")
    return [(a + timedelta(days=i)).isoformat() for i in range((b - a).days + 1)]


def build_csv(records: list, delimiter: str = ",", decimal_comma: bool = False) -> str:
    """Una fila por captura. Celda vacia = dato no disponible."""
    out = io.StringIO(newline="")
    w = csv.writer(out, delimiter=DELIMITERS.get(delimiter, ","), lineterminator="\r\n")
    w.writerow([c for c, _ in COLUMNS])
    for r in records:
        w.writerow([_fmt(_get(r, path), decimal_comma) for _, path in COLUMNS])
    return out.getvalue()


# --------------------------------------------------------------------------- resumen

def _fit(pairs: list) -> dict | None:
    """Medidas de ajuste a partir de pares (detectado, real)."""
    n = len(pairs)
    if n == 0:
        return None
    errors = [p - g for p, g in pairs]
    rel = [abs(p - g) / g for p, g in pairs if g > 0]
    mean_g = sum(g for _, g in pairs) / n
    mean_p = sum(p for p, _ in pairs) / n
    ss_res = sum(e * e for e in errors)
    ss_tot = sum((g - mean_g) ** 2 for _, g in pairs)
    var_p = sum((p - mean_p) ** 2 for p, _ in pairs)
    cov = sum((p - mean_p) * (g - mean_g) for p, g in pairs)
    return {
        "n": n,
        "mae": round(sum(abs(e) for e in errors) / n, 4),
        "rmse": round(math.sqrt(ss_res / n), 4),
        "bias": round(sum(errors) / n, 4),                         # > 0: cuenta de mas
        "mapePct": round(100 * sum(rel) / len(rel), 2) if rel else None,
        "exactRate": round(sum(1 for e in errors if e == 0) / n, 4),
        "within1Rate": round(sum(1 for e in errors if abs(e) <= 1) / n, 4),
        "r2": round(1 - ss_res / ss_tot, 4) if ss_tot > 0 else None,
        "pearsonR": round(cov / math.sqrt(var_p * ss_tot), 4) if var_p > 0 and ss_tot > 0 else None,
    }


def _describe(values: list) -> dict | None:
    if not values:
        return None
    v = sorted(values)
    return {"n": len(v), "mean": round(sum(v) / len(v), 3), "min": round(v[0], 3), "max": round(v[-1], 3),
            "p95": round(v[int(0.95 * (len(v) - 1))], 3)}


def summarize(records: list) -> dict:
    """Resumen de una exportacion: ajuste del modelo (con y sin preproceso) y metricas de proceso."""
    recs = [to_plain(r) for r in records]
    with_gt = [r for r in recs if _get(r, "groundTruth.value") is not None]
    processed = [(r["personCount"], r["groundTruth"]["value"]) for r in with_gt]
    baseline = [(r["baseline"]["personCount"], r["groundTruth"]["value"]) for r in with_gt if r.get("baseline")]
    effect = {"improved": 0, "equal": 0, "worsened": 0}
    for r in with_gt:
        if r.get("baselineError") and r.get("countError"):
            d = r["baselineError"]["absError"] - r["countError"]["absError"]
            effect["improved" if d > 0 else "worsened" if d < 0 else "equal"] += 1
    metrics = {}
    for f in METRIC_FIELDS:
        vals = [v for v in (_get(r, "metrics." + f) for r in recs) if isinstance(v, (int, float)) and not isinstance(v, bool)]
        metrics[f] = _describe(vals)
    return {
        "captures": len(recs), "withRealCount": len(with_gt),
        "fit": {"withPreprocessing": _fit(processed), "withoutPreprocessing": _fit(baseline)},
        "preprocessingEffect": effect if baseline else None,
        "metrics": metrics,
    }


def summary_csv(summary: dict, delimiter: str = ",", decimal_comma: bool = False) -> str:
    out = io.StringIO(newline="")
    w = csv.writer(out, delimiter=DELIMITERS.get(delimiter, ","), lineterminator="\r\n")
    w.writerow(["grupo", "medida", "valor"])
    w.writerow(["general", "captures", summary["captures"]])
    w.writerow(["general", "withRealCount", summary["withRealCount"]])
    for name, fit in summary["fit"].items():
        for k, v in (fit or {}).items():
            w.writerow(["fit." + name, k, _fmt(v, decimal_comma)])
    for k, v in (summary.get("preprocessingEffect") or {}).items():
        w.writerow(["preprocessingEffect", k, v])
    for name, d in summary["metrics"].items():
        for k, v in (d or {}).items():
            w.writerow(["metrics." + name, k, _fmt(v, decimal_comma)])
    return out.getvalue()
