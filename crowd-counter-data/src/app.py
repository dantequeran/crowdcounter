"""
Unica funcion Lambda del backend.

    POST /captures     recepcion de una captura (imagenes + resultado + metricas + valor real)
    GET  /export       explotacion: CSV o JSON de un intervalo de dias, con filtros de modelo y entorno
    POST /corrections  correccion del valor real de una captura ya guardada
"""
import base64
import json
import os
from datetime import datetime, timezone

import boto3
from boto3.dynamodb.conditions import Key
from botocore.exceptions import ClientError

import core

TABLE = os.environ.get("TABLE", "")
BUCKET = os.environ.get("BUCKET", "")
URL_TTL = int(os.environ.get("URL_TTL", "3600"))
MAX_EXPORT_DAYS = 31
MAX_EXPORT_ROWS = 5000
CONTENT_TYPES = {"jpg": "image/jpeg", "png": "image/png"}
HEADERS = {"Access-Control-Allow-Origin": "*", "Content-Type": "application/json"}

_s3 = _table = None


def s3():
    global _s3
    if _s3 is None:
        _s3 = boto3.client("s3")
    return _s3


def table():
    global _table
    if _table is None:
        _table = boto3.resource("dynamodb").Table(TABLE)
    return _table


def respond(status: int, body) -> dict:
    return {"statusCode": status, "headers": HEADERS, "body": json.dumps(core.to_plain(body))}


def handler(event, _context):
    method, path = event.get("httpMethod", ""), event.get("resource") or event.get("path") or ""
    if method == "POST" and path.endswith("/captures"):
        return ingest(event)
    if method == "GET" and path.endswith("/export"):
        return export(event)
    if method == "POST" and path.endswith("/corrections"):
        return correct(event)
    return respond(404, {"error": "ruta no encontrada"})


# --------------------------------------------------------------------------- recepcion

def ingest(event):
    raw = event.get("body") or ""
    if event.get("isBase64Encoded"):
        raw = base64.b64decode(raw).decode("utf-8", errors="replace")
    try:
        capture, images = core.parse_capture(raw)
    except core.ValidationError as e:
        return respond(e.status, {"error": str(e)})

    now = datetime.now(timezone.utc)
    received_at = now.strftime("%Y-%m-%dT%H:%M:%S.") + f"{now.microsecond // 1000:03d}Z"
    day = received_at[:10]
    cid, dev = capture["captureId"], capture["deviceId"]
    prefix = f"images/{dev}/{day.replace('-', '/')}/{cid}"

    raw_bytes, raw_ext = images["raw"]
    item = {**capture, "day": day, "receivedAt": received_at, "imageKey": f"{prefix}.{raw_ext}"}
    uploads = [(item["imageKey"], raw_bytes, raw_ext)]
    if images["processed"]:
        pre_bytes, pre_ext = images["processed"]
        item["processedImageKey"] = f"{prefix}_pre.{pre_ext}"
        uploads.append((item["processedImageKey"], pre_bytes, pre_ext))

    # Imagenes primero: nunca queda un registro sin imagen
    for key, body, ext in uploads:
        s3().put_object(Bucket=BUCKET, Key=key, Body=body, ContentType=CONTENT_TYPES[ext])

    # Escritura condicional: reenviar la misma captura no la duplica
    created = True
    try:
        table().put_item(Item=item, ConditionExpression="attribute_not_exists(captureId)")
    except ClientError as e:
        if e.response["Error"]["Code"] != "ConditionalCheckFailedException":
            raise
        created = False
        item = table().get_item(Key={"captureId": cid}).get("Item", item)
        kept = (item.get("imageKey"), item.get("processedImageKey"))
        for key, _, _ in uploads:
            if key not in kept:
                s3().delete_object(Bucket=BUCKET, Key=key)

    return respond(201 if created else 200, {
        "captureId": cid, "receivedAt": item["receivedAt"], "duplicate": not created,
        "personCount": item["personCount"],
        "realCount": (item.get("groundTruth") or {}).get("value"),
        "countError": item.get("countError"),
        "baselineError": item.get("baselineError"),
    })


# --------------------------------------------------------------------------- explotacion

def query_days(days: list, device_id: str | None = None, limit: int | None = None) -> list:
    records = []
    for day in days:
        kwargs = {"IndexName": "byDay", "KeyConditionExpression": Key("day").eq(day)}
        while True:
            page = table().query(**kwargs)
            for it in page.get("Items", []):
                if device_id and it.get("deviceId") != device_id:
                    continue
                records.append(it)
                if limit and len(records) > limit:
                    return records
            if "LastEvaluatedKey" not in page:
                break
            kwargs["ExclusiveStartKey"] = page["LastEvaluatedKey"]
    return records


def export(event):
    q = event.get("queryStringParameters") or {}
    delimiter = q.get("delimiter", ",")
    decimal_comma = str(q.get("decimalComma", "false")).lower() == "true"
    device_id = q.get("deviceId")
    try:
        days = core.days_between(q.get("from"), q.get("to"))
        if len(days) > MAX_EXPORT_DAYS:
            raise ValueError(f"el intervalo maximo por peticion es de {MAX_EXPORT_DAYS} dias")
        if delimiter not in core.DELIMITERS:
            raise ValueError("delimiter debe ser ',', ';' o 'tab'")
        if device_id and not core.ID_RE.match(device_id):
            raise ValueError("deviceId no valido")
        model, environment = core.parse_filters(q)
    except ValueError as e:
        return respond(400, {"error": str(e)})

    records = query_days(days, device_id, MAX_EXPORT_ROWS)
    if model or environment:
        records = [r for r in records if core.matches(r, model, environment)]
    if len(records) > MAX_EXPORT_ROWS:
        return respond(413, {"error": f"mas de {MAX_EXPORT_ROWS} capturas: reduce el intervalo "
                                      "o usa tools/export_csv.py"})

    summary = core.summarize(records)
    if q.get("format") == "json":
        return export_json(q, days, records, summary)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S")
    base = f"exports/{stamp}/crowd-counter_{days[0]}_{days[-1]}"
    files = {
        "captures": (base + ".csv", core.build_csv(records, delimiter, decimal_comma)),
        "summary": (base + "_resumen.csv", core.summary_csv(summary, delimiter, decimal_comma)),
    }
    urls = {}
    for kind, (key, text) in files.items():
        # BOM UTF-8: Excel abre bien los acentos
        s3().put_object(Bucket=BUCKET, Key=key, Body=b"\xef\xbb\xbf" + text.encode("utf-8"),
                        ContentType="text/csv; charset=utf-8")
        name = key.rsplit("/", 1)[1]
        urls[kind] = s3().generate_presigned_url(
            "get_object", ExpiresIn=URL_TTL,
            Params={"Bucket": BUCKET, "Key": key, "ResponseContentDisposition": f'attachment; filename="{name}"'})
    return respond(200, {"from": days[0], "to": days[-1], "rows": len(records),
                         "csvUrl": urls["captures"], "summaryCsvUrl": urls["summary"], "summary": summary})


DASHBOARD_FIELDS = ("captureId", "deviceId", "receivedAt", "model", "confidenceThreshold", "imageWidth",
                    "imageHeight", "personCount", "detections", "baseline", "groundTruth", "countError",
                    "baselineError", "metrics", "preprocessing", "environment")


def export_json(q, days, records, summary):
    """
    Variante para el dashboard: devuelve el resumen y las capturas mas recientes en JSON,
    con enlaces temporales a las dos imagenes. No escribe ningun fichero en S3.
    """
    try:
        limit = max(1, min(200, int(q.get("limit", "50"))))
    except ValueError:
        limit = 50
    newest = sorted(records, key=lambda r: r.get("receivedAt", ""), reverse=True)[:limit]
    captures = []
    for r in newest:
        c = {k: r[k] for k in DASHBOARD_FIELDS if k in r}
        c["modelName"] = core.capture_model(r)
        c["environmentName"] = core.capture_environment(r)
        for src, dst in (("imageKey", "imageUrl"), ("processedImageKey", "processedImageUrl")):
            if r.get(src):
                c[dst] = s3().generate_presigned_url("get_object", ExpiresIn=URL_TTL,
                                                     Params={"Bucket": BUCKET, "Key": r[src]})
        captures.append(c)
    return respond(200, {"from": days[0], "to": days[-1], "rows": len(records),
                         "returned": len(captures), "summary": summary, "captures": captures})


# --------------------------------------------------------------------------- correccion del valor real

def correct(event):
    """
    Cambia el numero real de personas de una captura y recalcula sus errores.
    Cuerpo: {"captureId": "...", "value": 0..9999}. El valor original se conserva.
    """
    raw = event.get("body") or ""
    if event.get("isBase64Encoded"):
        raw = base64.b64decode(raw).decode("utf-8", errors="replace")
    try:
        data = json.loads(raw)
        capture_id = str(data.get("captureId", "")) if isinstance(data, dict) else ""
        value = data.get("value") if isinstance(data, dict) else None
    except ValueError:
        return respond(400, {"error": "JSON no valido"})
    if not core.ID_RE.match(capture_id):
        return respond(400, {"error": "captureId no valido"})
    if isinstance(value, bool) or not isinstance(value, int) or not 0 <= value <= 9999:
        return respond(400, {"error": "value debe ser un entero entre 0 y 9999"})

    item = table().get_item(Key={"captureId": capture_id}).get("Item")
    if not item:
        return respond(404, {"error": "captura no encontrada"})

    when = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    gt = core.corrected_ground_truth(item, value, when)
    error = core.count_error(int(item.get("personCount", 0)), value)
    names = {"#gt": "groundTruth", "#ce": "countError"}
    values = {":gt": gt, ":ce": error}
    expr = "SET #gt = :gt, #ce = :ce"
    baseline = item.get("baseline")
    base_error = core.count_error(int(baseline["personCount"]), value) if baseline else None
    if base_error:
        expr += ", #be = :be"
        names["#be"] = "baselineError"
        values[":be"] = base_error
    table().update_item(Key={"captureId": capture_id}, UpdateExpression=expr,
                        ConditionExpression="attribute_exists(captureId)",
                        ExpressionAttributeNames=names, ExpressionAttributeValues=values)
    return respond(200, {"captureId": capture_id, "personCount": item.get("personCount"),
                         "groundTruth": gt, "countError": error, "baselineError": base_error})
