"""Private API subprocess. Receive completed survey batches via stdin, never files or command-line text."""
import datetime
import os
from pathlib import Path
import sys

# Isolated Python omits the working directory and user packages. Import only the packaged tools.
sys.path.insert(0,str(Path(__file__).resolve().parent))
os.environ["METAGROW_SURVEY_BUILD"]="rolling"
from refresh import refresh
from study import receive

if __name__=="__main__":
    root=Path(sys.argv[1])
    day=datetime.date.fromisoformat(sys.argv[2])
    if not root.is_absolute() or not root.is_dir():
        raise ValueError("Missing private storage directory")
    required=[g+k for g in "BM" for k in ("check","plant","notes","fields","prose")]+["Bcomments"]
    refresh(receive(required),root,server_day=day)
