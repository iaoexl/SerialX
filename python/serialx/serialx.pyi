from typing import Any, Dict, Optional, Tuple, TypedDict

class RpcError(TypedDict):
    code: int
    message: str

class RunResult(TypedDict):
    ok: bool
    exitCode: int
    message: str
    durationMs: int

def run_script(params: Dict[str, Any]) -> Tuple[Optional[RunResult], Optional[RpcError]]: ...
def _write_response(request_id: int, result: Optional[Dict[str, Any]] = ..., error: Optional[RpcError] = ...) -> None: ...
def main() -> None: ...
