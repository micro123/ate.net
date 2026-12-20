"""Read-only local MCP client. Requires the Python MCP SDK (checked with 1.30.0)."""

import argparse
import asyncio
from getpass import getpass
import re
import sys

import httpx
from mcp import ClientSession
from mcp.client.streamable_http import streamable_http_client


async def check(port: int, token: str | None) -> None:
    if not 1024 <= port <= 65535 or (token is None and port != 7463) or (
        token is not None and not re.fullmatch(r"[0-9A-F]{64}", token)
    ):
        raise ValueError("Invalid local port or token")
    url = f"http://127.0.0.1:{port}/mcp"
    headers = {} if token is None else {"Authorization": "Bearer " + token}
    async with httpx.AsyncClient(headers=headers,
                                 trust_env=False, follow_redirects=False, timeout=45.0) as http:
        async with streamable_http_client(url, http_client=http) as (rx, tx, _):
            async with ClientSession(rx, tx) as client:
                hello = await client.initialize()
                if hello.serverInfo.name != "ate-studio":
                    raise RuntimeError("Unexpected MCP server")
                if token is not None:
                    print("Approve this connection in Studio.", flush=True)
                names = [tool.name for tool in (await client.list_tools()).tools]
                if "ate_context" not in names:
                    raise RuntimeError("No approved Studio grant")
                reply = await client.call_tool("ate_context", {})
                info = reply.structuredContent
                if reply.isError or not info or sorted(info["actions"]) != sorted(names):
                    raise RuntimeError("Tool list and Studio scope differ")
                if token is None and not (info.get("development") and info.get("document") == "workflow"):
                    raise RuntimeError("Unexpected development scope")
                if "ate_workflow_guide" in names:
                    guide = await client.call_tool("ate_workflow_guide", {"version": info["version"]})
                    if guide.isError or not guide.structuredContent.get("routes"):
                        raise RuntimeError("Missing workflow instructions")
                print(f"OK {hello.protocolVersion} {len(names)} tools")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Check a running local Studio MCP HTTP grant")
    parser.add_argument("--port", type=int, default=7463)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--development", action="store_true", help="Use the one-click workflow on port 7463 without a token")
    mode.add_argument("--token-stdin", action="store_true", help="Read from a private pipe for automated checks")
    args = parser.parse_args()
    try:
        secret = None if args.development else (
            sys.stdin.readline().strip() if args.token_stdin else getpass("Studio bearer token: ")
        )
        asyncio.run(check(args.port, secret))
    except Exception as exc:
        # Never print headers, raw RPC responses, a URL from a redirect, or user data.
        sys.exit(f"Check failed ({type(exc).__name__}). Check the Studio listener and selected connection mode.")
