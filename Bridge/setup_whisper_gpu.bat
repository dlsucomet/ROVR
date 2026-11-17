@echo off
rem Sets up speech to text on this PC's NVIDIA GPU for the bridge (once per PC, and again after a driver
rem update): downloads whisper.cpp's CUDA build and the large-v3-turbo and small.en models into
rem Bridge\whisper\, then warms Whisper up so its GPU code is compiled before a participant's first
rem sentence. See setup_whisper_gpu.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup_whisper_gpu.ps1"
pause
