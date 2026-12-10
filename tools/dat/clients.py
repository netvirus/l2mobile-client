"""The client the assets are taken from.

Defaults to GoD Awakening (original 414 world/assets). For Gracia Final tables set:
  L2_CLIENT=D:/L2GF
  L2_SYS=D:/L2GF/system          (or 'D:/L2GF/system - ingles')
  L2_LANG=e
"""
import os

GOD = 'C:/Games/Lineage_II_GoD_Awakening'
HF = 'C:/Games/Lineage2_HF'
GF = 'D:/L2GF'
CLIENT = os.environ.get('L2_CLIENT', GOD).replace(chr(92), '/')
if os.environ.get('L2_SYS'):
    SYS = os.environ['L2_SYS'].replace(chr(92), '/')
elif os.path.isdir(f'{CLIENT}/system'):
    SYS = f'{CLIENT}/system'
elif os.path.isdir(f'{CLIENT}/system-ru'):
    SYS = f'{CLIENT}/system-ru'
elif os.path.isdir(f'{CLIENT}/system - ingles'):
    SYS = f'{CLIENT}/system - ingles'
else:
    SYS = f'{CLIENT}/system'
IS_GOD = CLIENT.rstrip('/').lower() == GOD.lower()
IS_GF = CLIENT.rstrip('/').lower() in (GF.lower(), 'd:/l2gf')
