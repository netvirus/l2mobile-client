@echo off
cd /d "%~dp0"
set L2_SYS=D:\L2GF\system
python gf_dat_viewer.py --sys "%L2_SYS%"
if errorlevel 1 pause
