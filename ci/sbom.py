#!/usr/bin/env python3
"""CycloneDX 1.5 SBOM from the NuGet lock files (exact resolved versions and SHA-512 content hashes)."""
import base64, glob, json, sys, uuid, datetime, re

root = sys.argv[1] if len(sys.argv) > 1 else "."
version = re.search(r"<Version>([^<]+)</Version>", open(f"{root}/Directory.Build.props").read()).group(1)
comps = {}
for lock in sorted(glob.glob(f"{root}/src/*/packages.lock.json")):
    data = json.load(open(lock))
    for tfm, pkgs in data.get("dependencies", {}).items():
        for name, info in pkgs.items():
            if info.get("type") == "Project":
                continue
            v = info.get("resolved")
            key = (name.lower(), v)
            c = comps.setdefault(key, {
                "type": "library", "name": name, "version": v,
                "purl": f"pkg:nuget/{name}@{v}", "bom-ref": f"pkg:nuget/{name}@{v}",
                "scope": "required",
                "properties": [],
            })
            if info.get("contentHash") and "hashes" not in c:
                c["hashes"] = [{"alg": "SHA-512", "content": base64.b64decode(info["contentHash"]).hex()}]
            kind = "direct" if info.get("type") == "Direct" else "transitive"
            prop = {"name": "titan:dependency", "value": kind}
            if prop not in c["properties"]:
                c["properties"].append(prop)
bom = {
    "bomFormat": "CycloneDX", "specVersion": "1.5", "version": 1,
    "serialNumber": "urn:uuid:" + str(uuid.uuid5(uuid.NAMESPACE_URL, "titan-" + version + "-" + ",".join(sorted(c["purl"] for c in comps.values())))),
    "metadata": {
        "component": {"type": "application", "name": "PC OPTIMIZER PRO - TITAN EDITION", "version": version,
                      "supplier": {"name": "VOLT MACHYNE"}, "licenses": [{"license": {"id": "MIT"}}]},
        "properties": [{"name": "runtime", "value": "Microsoft .NET 8 (Desktop Runtime, self-contained win-x64)"}],
    },
    "components": sorted(comps.values(), key=lambda c: c["purl"].lower()),
}
json.dump(bom, sys.stdout, indent=1)
print()
