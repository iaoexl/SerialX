"""SerialX 脚本子进程：stdio 上每行一条 JSON-RPC 2.0 消息。

仅允许导入 os；文件访问与网络默认关闭。用户脚本的 stdout/stderr 被捕获，
不会污染 JSON-RPC 协议流。
"""
import builtins
import contextlib
import io
import json
import sys
import time
import traceback

_ALLOWED_IMPORTS = {"os"}


def _configure_streams():
    for stream in (sys.stdin, sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except (AttributeError, ValueError):
            pass


def _make_globals(params):
    original_import = builtins.__import__

    def guarded_import(name, globals=None, locals=None, fromlist=(), level=0):
        root = name.split(".", 1)[0]
        if root not in _ALLOWED_IMPORTS:
            raise ImportError("模块 import %s 不在白名单（仅允许 os）" % root)
        return original_import(name, globals, locals, fromlist, level)

    safe_builtins = dict(vars(builtins))
    safe_builtins["__import__"] = guarded_import
    if not params.get("allowFileSystem", False):
        def blocked_open(*args, **kwargs):
            raise PermissionError("文件访问未授权（AllowFileSystem=false）")
        safe_builtins["open"] = blocked_open

    return {"__builtins__": safe_builtins, "__name__": "__main__"}


def _apply_memory_limit(limit_mb):
    if not limit_mb or limit_mb <= 0:
        return
    try:
        import resource
        limit = int(limit_mb) * 1024 * 1024
        resource.setrlimit(resource.RLIMIT_AS, (limit, limit))
    except (ImportError, ValueError, OSError):
        pass


def run_script(params):
    path = params.get("path", "")
    with builtins.open(path, "r", encoding="utf-8") as source_file:
        source = source_file.read()

    _apply_memory_limit(int(params.get("memoryLimitMb", 0) or 0))
    capture = io.StringIO()
    started = time.monotonic()
    try:
        with contextlib.redirect_stdout(capture), contextlib.redirect_stderr(capture):
            code = compile(source, path, "exec")
            exec(code, _make_globals(params))
        duration_ms = int((time.monotonic() - started) * 1000)
        return {
            "ok": True,
            "exitCode": 0,
            "message": capture.getvalue().strip(),
            "durationMs": duration_ms,
        }, None
    except BaseException:
        message = (capture.getvalue() + traceback.format_exc()).strip()
        duration_ms = int((time.monotonic() - started) * 1000)
        return None, {"code": -32000, "message": message}


def _write_response(request_id, result=None, error=None):
    response = {"jsonrpc": "2.0", "id": request_id}
    if error is not None:
        response["error"] = error
    else:
        response["result"] = result
    sys.stdout.write(json.dumps(response, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def main():
    _configure_streams()
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            request = json.loads(line)
            request_id = int(request.get("id", 0))
            method = request.get("method", "")
            params = request.get("params", {})
        except (ValueError, TypeError):
            _write_response(0, error={"code": -32700, "message": "JSON-RPC 请求解析失败"})
            continue

        if method == "hello":
            _write_response(request_id, {"ready": True, "version": 1})
        elif method == "run":
            result, error = run_script(params)
            _write_response(request_id, result, error)
        elif method == "shutdown":
            _write_response(request_id, {"ready": True})
            break
        else:
            _write_response(request_id, error={"code": -32601, "message": "未知方法 %s" % method})


if __name__ == "__main__":
    main()
