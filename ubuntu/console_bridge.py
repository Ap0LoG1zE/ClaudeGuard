"""Restore a controlling terminal for interactive CLI sessions behind OCI pipes."""
import contextlib
import os
from pathlib import Path
import pty
import signal
import sys
import termios
import tty


@contextlib.contextmanager
def forward(size):
    if not size:
        yield
        return

    def resize(*_):
        rows, cols = termios.tcgetwinsize(0)
        size.write_text(f'{rows} {cols}')

    saved = termios.tcgetattr(0)
    old = signal.signal(signal.SIGWINCH,resize)
    try:
        resize()
        tty.setraw(0)
        yield
    finally:
        signal.signal(signal.SIGWINCH,old)
        termios.tcsetattr(0,termios.TCSADRAIN,saved)


def run(size,command):
    pid,fd = pty.fork()
    if pid==0:
        os.execvp(command[0],command)

    def resize(*_):
        try:
            rows,cols = map(int,size.read_text().split())
            termios.tcsetwinsize(fd,(rows,cols))
        except (OSError,ValueError,OverflowError):
            pass
    resize()
    signal.signal(signal.SIGALRM,resize)
    signal.setitimer(signal.ITIMER_REAL,0.5,0.5)
    import selectors
    with selectors.DefaultSelector() as sel:
        sel.register(fd,selectors.EVENT_READ)
        sel.register(0,selectors.EVENT_READ)
        try:
            while True:
                for key,_ in sel.select():
                    data = os.read(key.fd,8192)
                    if not data:
                        return
                    dst = 1 if key.fd==fd else fd
                    while data:
                        data=data[os.write(dst,data):]
        except OSError:
            pass
        finally:
            signal.setitimer(signal.ITIMER_REAL,0)
            os.close(fd)
            _,status=os.waitpid(pid,0)
            sys.exit(os.waitstatus_to_exitcode(status))


if __name__=='__main__':
    run(Path(sys.argv[1]),sys.argv[2:])
