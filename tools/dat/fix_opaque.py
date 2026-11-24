"""Static textures that UE2 draws opaque although their png has alpha: the texture has neither bMasked nor
bAlphaTexture (tools/dat/texture_flags.py), the material gives no Opacity, no alpha test and no blending.
Their alpha is a specular / detail mask; cutting it away made walls disappear (Dion houses).
Output: assets/stex/opaque.txt (file names); StaticObjects draws those without alpha scissor.
Usage: python fix_opaque.py"""
import hashlib, json, os, re
import build_static as bs
import build_npcs

FLAGS = json.load(open(os.path.join(bs.ROOT, 'tools', 'umodel-test', 'texture_flags.json')))


def flagged(png):
    pkg = os.path.basename(os.path.dirname(os.path.dirname(png))).lower()
    return os.path.splitext(os.path.basename(png))[0].lower() in FLAGS.get(pkg, {})


def alpha_test(material, pkg, depth=0):
    """A material in the chain asks for alpha testing (FinalBlend AlphaTest, Shader / Combiner opacity...)."""
    mat = build_npcs.pick(bs.files()['mat'].get(material.lower()), pkg)
    if not mat or depth > 4:
        return False
    # "Opacity = None" is no opacity (oren_temple_alpha: the alpha channel is a glow mask)
    props = mat[:-4] + '.props.txt'
    text = open(props, encoding='latin-1').read() if os.path.exists(props) else ''
    text += open(mat, encoding='latin-1').read()
    if re.search(r'(AlphaTest|bAlphaTest)\s*=\s*True', text) or re.search(r'^\s*Opacity\s*=\s*(?!None\b)\S', text, re.M):
        return True
    for inner in re.findall(r"(?:Material|Diffuse|Texture)\s*=\s*(?:\w+')?([\w.]+)", text):
        if alpha_test(inner.split('.')[-1], pkg, depth + 1):
            return True
    return False


def main():
    f = bs.files()
    opaque, keep = set(), set()
    for kind in ('png', 'mat'):
        for key, entries in f[kind].items():
            for pkg, _ in entries:
                diffuse, opacity, spec = build_npcs.resolve(key, pkg, f)
                if not diffuse:
                    continue
                blend = bs.blend_of(key, pkg)
                if blend:
                    continue
                tag = hashlib.md5(f'{diffuse}|{opacity}|{spec}|{blend}|1'.encode()).hexdigest()[:12]
                name = f'{tag}.png'
                if not os.path.exists(os.path.join(bs.STEX, name)):
                    continue
                if opacity or flagged(diffuse) or (kind == 'mat' and alpha_test(key, pkg)):
                    keep.add(name)
                else:
                    opaque.add(name)
    opaque -= keep
    open(os.path.join(bs.STEX, 'opaque.txt'), 'w').write('\n'.join(sorted(opaque)) + '\n')
    print('opaque', len(opaque), 'kept alpha', len(keep))


if __name__ == '__main__':
    main()
