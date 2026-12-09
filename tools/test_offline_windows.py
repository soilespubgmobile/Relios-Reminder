"""Run the published Windows application under a fresh, networkless AppContainer."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import uuid


class StartupInfo(c.Structure):
    _fields_ = [('size', w.DWORD), ('reserved', w.LPWSTR), ('desktop', w.LPWSTR), ('title', w.LPWSTR),
                *[(name, w.DWORD) for name in ('x', 'y', 'width', 'height', 'columns', 'rows', 'fill', 'flags')],
                ('show', w.WORD), ('reserved_size', w.WORD), ('reserved_data', c.c_void_p),
                ('stdin', w.HANDLE), ('stdout', w.HANDLE), ('stderr', w.HANDLE)]


class StartupInfoEx(c.Structure):
    _fields_ = [('startup', StartupInfo), ('attributes', c.c_void_p)]


class SecurityCapabilities(c.Structure):
    _fields_ = [('sid', c.c_void_p), ('capabilities', c.c_void_p), ('count', w.DWORD), ('reserved', w.DWORD)]


class ProcessInfo(c.Structure):
    _fields_ = [('process', w.HANDLE), ('thread', w.HANDLE), ('pid', w.DWORD), ('tid', w.DWORD)]


def check(success):
    if not success:
        raise c.WinError(c.get_last_error())


def run(executable, report):
    kernel = c.WinDLL('kernel32', use_last_error=True)
    userenv = c.WinDLL('userenv', use_last_error=True)
    advapi = c.WinDLL('advapi32', use_last_error=True)
    profile = 'ReliosOffline.' + uuid.uuid4().hex
    sid = c.c_void_p()
    hr = userenv.CreateAppContainerProfile(profile, profile, profile, None, 0, c.byref(sid))
    if hr:
        raise OSError(f'CreateAppContainerProfile returned {hr:#x}')
    try:
        with tempfile.TemporaryDirectory(prefix='ReliosOffline-') as temporary:
            folder = Path(temporary)
            application = folder / 'ReliosReminder.exe'
            shutil.copyfile(executable, application)
            sid_text = w.LPWSTR()
            check(advapi.ConvertSidToStringSidW(sid, c.byref(sid_text)))
            try:
                subprocess.run(['icacls', str(folder), '/grant', '*' + sid_text.value + ':(OI)(CI)M'],
                               check=True, stdout=subprocess.DEVNULL)
            finally:
                kernel.LocalFree(c.cast(sid_text, c.c_void_p))
            os.environ['TEMP'] = os.environ['TMP'] = temporary
            os.environ['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = str(folder / 'bundle')
            child_report = folder / 'report.txt'
            args = c.create_unicode_buffer(subprocess.list2cmdline([str(application), '--smoke-test', str(child_report)]))
            size = c.c_size_t()
            kernel.InitializeProcThreadAttributeList(None, 1, 0, c.byref(size))
            attributes = c.create_string_buffer(size.value)
            check(kernel.InitializeProcThreadAttributeList(attributes, 1, 0, c.byref(size)))
            try:
                capabilities = SecurityCapabilities(sid, None, 0, 0)
                # PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, with no capability SIDs.
                check(kernel.UpdateProcThreadAttribute(attributes, 0, 0x00020009, c.byref(capabilities),
                                                       c.sizeof(capabilities), None, None))
                startup = StartupInfoEx()
                startup.startup.size = c.sizeof(startup)
                startup.attributes = c.cast(attributes, c.c_void_p)
                process = ProcessInfo()
                check(kernel.CreateProcessW(str(application), args, None, None, False, 0x80000, None,
                                            temporary, c.byref(startup), c.byref(process)))
                try:
                    if kernel.WaitForSingleObject(w.HANDLE(process.process), 90000) != 0:
                        kernel.TerminateProcess(w.HANDLE(process.process), 1)
                        kernel.WaitForSingleObject(w.HANDLE(process.process), 5000)
                        raise TimeoutError('Offline EXE did not finish.')
                    code = w.DWORD()
                    check(kernel.GetExitCodeProcess(w.HANDLE(process.process), c.byref(code)))
                finally:
                    kernel.CloseHandle(w.HANDLE(process.thread))
                    kernel.CloseHandle(w.HANDLE(process.process))
            finally:
                kernel.DeleteProcThreadAttributeList(attributes)
            if child_report.is_file():
                shutil.copyfile(child_report, report)
            if code.value or not child_report.is_file():
                raise RuntimeError(f'Offline EXE returned {code.value}, report present: {child_report.is_file()}')
            summary = re.search(r'^RESULT: (\d+)/\1 PASS\s*$', report.read_text(encoding='utf-8-sig'), re.MULTILINE)
            if not summary or int(summary[1]) == 0:
                raise RuntimeError('Offline EXE did not produce a passing summary.')
            print('AppContainer network capabilities: 0. ' + summary[0].strip())
    finally:
        userenv.DeleteAppContainerProfile(profile)
        advapi.FreeSid(sid)


if __name__ == '__main__':
    run(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
