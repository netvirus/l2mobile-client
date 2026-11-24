"""The client the assets are taken from. The world of the server is GoD (geodata, Giran, spawns), so the default is
the GoD Awakening client; L2_CLIENT=C:/Games/Lineage2_HF picks the HF one (its system folder is system-ru)."""
import os

GOD = 'C:/Games/Lineage_II_GoD_Awakening'
HF = 'C:/Games/Lineage2_HF'
CLIENT = os.environ.get('L2_CLIENT', GOD).replace(chr(92), '/')
SYS = f'{CLIENT}/system' if os.path.isdir(f'{CLIENT}/system') else f'{CLIENT}/system-ru'
IS_GOD = CLIENT.rstrip('/').lower() == GOD.lower()
