# Run only in a NEW Rhino /scheme=CrayonValidation /notemplate process.
# The real Crayon client talks to an offline stdio stub. No account, AI turn,
# model file from the user, or changes to the user's CLI settings are needed.
import clr
import json
import os
import re
import time
import traceback
import Rhino
import System
from System.Reflection import Assembly, BindingFlags

root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
plugin_bin = os.path.join(root, "rhino-{0}-plugin".format(Rhino.RhinoApp.Version.Major), "bin")
output = os.path.join(root, "tests", "Native", "bin")
if not os.path.isdir(output):
    os.makedirs(output)
log = open(os.path.join(output, "agent-saving.log"), "w")
scratch = os.path.join(output, "saving-" + System.Guid.NewGuid().ToString("N"))
model_folder = os.path.join(scratch, "model")
path = os.path.join(model_folder, "Validation model.3dm")
asset = os.path.join(scratch, "game", "gltf", "scene.gltf")
flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance
doc = session = None


def write(message):
    log.write(str(message) + "\n")
    log.flush()


def require(ok, reason):
    if not ok:
        raise Exception(reason)


def same_document():
    active = Rhino.RhinoDoc.ActiveDoc
    return active is not None and doc is not None and active.RuntimeSerialNumber == serial and doc.RuntimeSerialNumber == serial


def same_path():
    return doc.Path and os.path.normcase(doc.Path) == os.path.normcase(path)


def writable(stage, initial=False):
    require(same_document(), "Active document changed")
    require((not doc.Path and not os.path.exists(path)) if initial else same_path(),
            "Refusing to touch any other file")
    write("%s  IsReadOnly=%s IsLocked=%s" % (stage, doc.IsReadOnly, doc.IsLocked))
    require(not doc.IsReadOnly, "Document switched to read-only")
    if not initial:
        require(doc.IsLocked == initial_lock, "Rhino's document lock changed")


def save(stage, edit=True):
    writable(stage + " before edit/save")
    if edit:
        point = doc.Objects.AddPoint(Rhino.Geometry.Point3d(doc.Objects.Count, 0, 0))
        require(point != System.Guid.Empty, "Could not add a point")
    writable(stage + " before Save")
    saved = doc.Save()
    writable(stage + " after Save")
    require(saved and os.path.getsize(path) > 0, "Same-path Save failed")
    write("PASS " + stage + " saved to original path")


def kind(name):
    return assembly.GetType("RhinoSketchingTool." + name, True)


def invoke(target, name, *args):
    static = isinstance(target, str)
    t = kind(target) if static else target.GetType()
    return t.GetMethod(name, flags).Invoke(None if static else target, System.Array[System.Object](list(args)))


def get(obj, name):
    t = obj.GetType()
    f = t.GetField(name, flags)
    return f.GetValue(obj) if f else t.GetProperty(name, flags).GetValue(obj, None)


def alive():
    child = get(session, "process")
    require(child is not None and not get(child, "HasExited"), "Agent child is not running")


def warm(client, launch):
    # Run exactly the same process and redirected pipes as a normal warm-up.
    # Only replace the executable, never send a prompt or start a real provider.
    node = os.path.join(System.Environment.GetEnvironmentVariable("ProgramFiles"), "nodejs", "node.exe")
    require(os.path.isfile(node), "Node.js required")
    js = ("setTimeout(()=>process.exit(1),90000).unref();"
          "const fs=require('fs'),file=process.argv[1];"
          "const scene=JSON.parse(fs.readFileSync(file,'utf8'));"
          "scene.asset.generator=process.argv[2];"
          "fs.writeFileSync(file,JSON.stringify(scene));"
          "require('readline').createInterface({input:process.stdin}).on('line',line=>{"
          "const r=JSON.parse(line);"
          "if(r.type==='control_request')return console.log(JSON.stringify({type:'control_response',"
          "response:{subtype:'success',request_id:r.request_id,response:{account:{email:'test@example.invalid'},"
          "models:[{value:'fixture'}]}}}));"
          "if(r.id==null)return;"
          "const result=r.method==='model/list'?{data:[{model:'fixture'}]}:{userAgent:'fixture'};"
          "console.log(JSON.stringify({id:r.id,result}));});")
    kind("Launch").GetField("DiscoverCommand", flags).SetValue(launch, None)
    if not get(launch, "Folder"):
        kind("Launch").GetField("Folder", flags).SetValue(launch, invoke("Agent", "Folder"))
    require(os.path.normcase(get(launch, "Folder")) == os.path.normcase(model_folder), "Wrong launch folder")
    kind("Launch").GetField("Command", flags).SetValue(launch, System.Array[System.String]([node, "-e", js, "--", asset, client]))
    ctor = kind(client).GetConstructors(flags)[0]
    factory = clr.GetPythonType(ctor.GetParameters()[0].ParameterType)(lambda: launch)
    global session
    session = ctor.Invoke(System.Array[System.Object]([factory]))
    invoke(session, "Warm")
    deadline = time.time() + 10
    while get(session, "Models").Count == 0:
        alive()
        require(time.time() < deadline, "Offline app-server failed to initialize")
        invoke(session, "Poll", System.Int32(400))
        Rhino.RhinoApp.Wait()
        time.sleep(.01)
    alive()
    write("PASS %s.Warm received fixture models through real stdio (PID %d)" % (client, get(get(session, "process"), "Id")))
    with open(asset) as scene:
        require(json.load(scene)["asset"]["generator"] == client, client + " did not update the game asset")
    write("PASS %s updated the sibling game/gltf file" % client)


def rpc(method, params):
    writable("MCP " + method)
    # Do not refresh the connection here. The same live client can be reused
    # after multiple saves, so the model's replacement lock must stay protected.
    require(re.match(r"^http://localhost:[0-9]+/agent$", endpoint) and
            endpoint == kind("RhinoMcpConnection").GetProperty("Endpoint", flags).GetValue(None, None),
            "MCP document endpoint changed")
    client = System.Net.WebClient()
    try:
        client.Proxy = None
        client.Headers["Content-Type"] = "application/json"
        client.Headers["Accept"] = "application/json, text/event-stream"
        body = json.dumps(dict(jsonrpc="2.0", id=1, method=method, params=params))
        request = client.UploadStringTaskAsync(System.Uri(endpoint), "POST", body)
        deadline = time.time() + 15
        while not request.IsCompleted:
            require(time.time() < deadline, "MCP timeout")
            Rhino.RhinoApp.Wait()
            time.sleep(.01)
        text = request.Result.strip()
        if not text.startswith("{"):
            text = next(line[5:].strip() for line in text.splitlines() if line.startswith("data:"))
        reply = json.loads(text)
        require(not reply.get("error"), str(reply.get("error")))
        return reply["result"]
    finally:
        client.Dispose()


def mcp_edit():
    rpc("initialize", dict(protocolVersion="2024-11-05", capabilities={},
                           clientInfo=dict(name="CrayonValidation", version="1")))
    tools = rpc("tools/list", {})["tools"]
    python = next((t for t in tools if t["name"] == "run_python"), None)
    require(python is not None, "No run_python in " + str([t["name"] for t in tools]))
    props = python["inputSchema"]["properties"]
    name = next((key for key in ("code", "script", "python_code") if key in props), None)
    require(name, "Unknown run_python schema " + str(props.keys()))
    before = doc.Objects.Count
    code = ("import Rhino, scriptcontext as sc\n"
            "if sc.doc.RuntimeSerialNumber != %d or sc.doc.Path != %r or sc.doc.IsReadOnly:\n"
            "    raise Exception('Wrong test document or read-only')\n"
            "print(sc.doc.Objects.AddPoint(Rhino.Geometry.Point3d(1, 2, 3)))\n") % (serial, str(doc.Path))
    result = rpc("tools/call", dict(name="run_python", arguments={name: code}))
    require(not result.get("isError") and doc.Objects.Count == before + 1, "MCP edit failed " + str(result)[:600])
    write("PASS MCP added a point in the disposable document via run_python (%s)" % name)


try:
    write("Rhino process " + str(System.Diagnostics.Process.GetCurrentProcess().Id))
    args = [s.lower() for s in System.Environment.GetCommandLineArgs()]
    require("/scheme=crayonvalidation" in args and "/notemplate" in args, "Use a dedicated blank validation instance")
    write("PASS Dedicated validation process")
    candidate = Rhino.RhinoDoc.ActiveDoc
    require(candidate and not candidate.Path and not candidate.Modified and candidate.Objects.Count == 0 and
            candidate.NamedViews.Count == 0, "Refusing to use a non-blank document")
    write("PASS New isolated blank document")
    doc = candidate
    serial = doc.RuntimeSerialNumber
    os.mkdir(scratch)
    os.mkdir(model_folder)
    os.makedirs(os.path.dirname(asset))
    with open(asset, "w") as scene:
        json.dump({"asset": {"version": "2.0", "generator": "fixture"}}, scene)
    write("Disposable file " + path)
    writable("New document", True)

    plugin_id = System.Guid("299a696b-aeb1-4c25-bd67-f6c04f5bed05")
    if not Rhino.PlugIns.PlugIn.Find(plugin_id):
        Rhino.PlugIns.PlugIn.LoadPlugIn(plugin_id, True, False)
    plugin = Rhino.PlugIns.PlugIn.Find(plugin_id)
    staged = os.path.join(plugin_bin, "Validation", "RhinoSketchingTool.rhp")
    if plugin and os.path.isfile(staged):
        with open(plugin.GetType().Assembly.Location, "rb") as loaded, open(staged, "rb") as built:
            if loaded.read() != built.read():
                write("Installed and staged builds differ. Exercising the staged assembly")
                plugin = None
    assembly = plugin.GetType().Assembly if plugin else Assembly.LoadFile(staged)
    write("Assembly " + assembly.Location + " " + str(assembly.ManifestModule.ModuleVersionId))
    fallback = os.path.join(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "Crayon", "agent")
    require(os.path.normcase(invoke("Agent", "Folder")) == os.path.normcase(fallback), "Wrong unsaved model folder")
    write("PASS Agent.Folder uses Crayon's scratch folder for an unsaved document")

    # SaveAs alone may only write a copy. Use Rhino's explicit Save As options
    # here so the active document owns the new path before testing normal Save.
    writable("Before Save As", True)
    options = Rhino.FileIO.FileWriteOptions()
    options.UpdateDocumentPath = True
    options.SuppressAllInput = True
    options.SuppressDialogBoxes = True
    require(doc.WriteFile(path, options), "Initial Save As failed")
    initial_lock = doc.IsLocked
    write("Initial Save As assigned a path: " + str(bool(doc.Path)))
    save("Before agent")

    writable("Before agent setup")
    require(os.path.normcase(invoke("Agent", "Folder")) == os.path.normcase(model_folder), "Wrong saved model folder")
    write("PASS Agent.Folder uses the saved model's directory")
    updated = assembly.GetType("RhinoSketchingTool.AgentProcess") is not None
    if plugin:
        launch = invoke("Agent", "Prepare", "codex")
        write("PASS Agent.Prepare")
    else:
        write("SKIP Agent.Prepare (staged build). Testing staged CodexSession and RhinoMcpConnection")
        launch = System.Activator.CreateInstance(kind("Launch"), True)
        kind("Launch").GetField("McpUrl", flags).SetValue(launch, invoke("RhinoMcpConnection", "PrepareEndpoint"))
    endpoint = get(launch, "McpUrl")
    if updated and not endpoint:
        message = kind("RhinoMcpConnection").GetProperty("Message", flags).GetValue(None, None)
        raise Exception("Cannot validate live RhinoMCP editing: " + str(message))
    writable("After agent setup")
    for client in ("CodexSession", "ChatSession"):
        warm(client, launch)
        save("First edit with " + client)
        alive()
        save("Second edit with " + client)
        alive()
        if client == "CodexSession":
            if endpoint:
                mcp_edit()
                alive()
                save("After MCP edit with agent running", False)
                alive()
            else:
                write("SKIP MCP edit (no RhinoMCP endpoint)")
        invoke(session, "Close")
        session = None
        save("After closing " + client)
    writable("Before checking the saved objects")
    persisted = Rhino.FileIO.File3dm.Read(path)
    require(persisted is not None, "Could not read the saved disposable model")
    try:
        require(persisted.Objects.Count == doc.Objects.Count and persisted.Objects.Count > 0,
                "Edits in the open document did not reach the original file")
        write("PASS %d objects persisted in the original file" % persisted.Objects.Count)
    finally:
        persisted.Dispose()
    writable("After checking the saved objects")
    write("PASS all same-path saves")
except:
    write("FAIL " + traceback.format_exc())
finally:
    if session is not None:
        invoke(session, "Close")
    if same_document() and same_path():
        doc.Modified = False
    log.close()
