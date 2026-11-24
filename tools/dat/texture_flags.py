"""Alpha flags of the client's textures (Texture bMasked / bAlphaTexture, from the .utx / .usx packages):
UE2 draws a plain texture with alpha test or blending only with one of these; otherwise its alpha channel is a
specular / detail mask and the texture is opaque. Output: tools/umodel-test/texture_flags.json
{package_lower: {texture_lower: "masked" | "alpha"}} (textures without a flag are not listed).
Usage: python texture_flags.py"""
import glob, json, os, sys
import clients
from clients import SYS
from concurrent.futures import ProcessPoolExecutor
import ue2

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CLIENT = clients.CLIENT
OUT = os.path.join(ROOT, 'tools', 'umodel-test', 'texture_flags.json')


def scan(path):
    try:
        p = ue2.Package(path)
        out = {}
        for e in p.of_class('Texture'):
            pr = p.props(e)[0]
            if pr.get('bMasked'):
                out[e.name.lower()] = 'masked'
            elif pr.get('bAlphaTexture'):
                out[e.name.lower()] = 'alpha'
        return os.path.splitext(os.path.basename(path))[0].lower(), out, None
    except Exception as ex:
        return os.path.splitext(os.path.basename(path))[0].lower(), {}, str(ex)


if __name__ == '__main__':
    paths = glob.glob(f'{CLIENT}/Textures/*.utx') + glob.glob(f'{CLIENT}/StaticMeshes/*.usx') + glob.glob(f'{CLIENT}/SysTextures/*.utx')
    result, errors = {}, 0
    with ProcessPoolExecutor(8) as ex:
        for pkg, flags, err in ex.map(scan, paths):
            if err:
                errors += 1
                print('  error', pkg, err[:80], flush=True)
            result[pkg] = flags
    json.dump(result, open(OUT, 'w'), indent=0)
    print('packages', len(result), 'flagged', sum(len(v) for v in result.values()), 'errors', errors)
