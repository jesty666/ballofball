import { spawnSync } from "node:child_process";

// Pass secrets through stdin rather than the process argument list; ignore ~/.curlrc.
export function curlRequest({ url, method = "GET", headers = {}, body, file }, execute = spawnSync) {
  const quote = (value) => {
    if (/[\r\n\0]/.test(String(value))) throw new Error("curl 配置值含无效控制字符");
    return `"${String(value).replaceAll("\\", "\\\\").replaceAll('"', '\\"')}"`;
  };
  const config = [`url = ${quote(url)}`, `request = ${quote(method)}`];
  for (const [name, value] of Object.entries(headers)) {
    if (!/^[A-Za-z0-9-]+$/.test(name)) throw new Error("无效的 HTTP 请求头名称");
    config.push(`header = ${quote(`${name}: ${value}`)}`);
  }
  if (body !== undefined) config.push(`data-binary = ${quote(JSON.stringify(body))}`);
  if (file) config.push(`upload-file = ${quote(file)}`);
  const result = execute("curl", ["--disable", "--config", "-", "--silent", "--show-error",
    "--proto", "=https", "--connect-timeout", "20", "--max-time", file ? "1800" : "120",
    "--write-out", "\n%{http_code}"], {
    input: config.join("\n") + "\n", encoding: "utf8", timeout: file ? 1_810_000 : 130_000,
    maxBuffer: 8 * 1024 ** 2,
  });
  // curl diagnostics can contain signed URLs. Report only its exit code.
  if (result.error || result.status !== 0)
    throw new Error(`curl 请求失败（${result.error?.code || result.status}），请检查网络、代理或超时；远端可能已接收部分内容`);
  const match = result.stdout.match(/\n(\d{3})$/);
  if (!match) throw new Error("curl 未返回 HTTP 状态码");
  return { status: Number(match[1]), text: result.stdout.slice(0, match.index) };
}

export function uploadRequest(upload, file) {
  const url = new URL(upload?.url);
  if (url.protocol !== "https:" || url.username || url.password || url.hash)
    throw new Error("GitCode 返回的上传地址无效");
  if (!upload.headers || typeof upload.headers !== "object" || Array.isArray(upload.headers))
    throw new Error("GitCode 未返回上传请求头");
  for (const [name, value] of Object.entries(upload.headers)) {
    if (!/^[A-Za-z0-9-]+$/.test(name) || typeof value !== "string" || /[\r\n\0]/.test(value) ||
      /^(authorization|cookie|host|private-token|proxy-authorization)$/i.test(name))
      throw new Error("GitCode 返回的上传请求头无效");
  }
  if (!Object.keys(upload.headers).some((name) => name.toLowerCase() === "content-type"))
    throw new Error("GitCode 上传请求头缺少 Content-Type");
  return { url: url.href, method: "PUT", headers: upload.headers, file };
}

