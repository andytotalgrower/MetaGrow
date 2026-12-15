"""Read completed batches from stdin. Pipe verified graph rows back to the API for SQL storage."""
import os
from pathlib import Path
import sys

# Isolated Python omits the working directory and user packages. Import only the packaged tools.
sys.path.insert(0,str(Path(__file__).resolve().parent))
os.environ["METAGROW_SURVEY_BUILD"]="rolling"
from graph import emit, visits
from study import receive

if __name__=="__main__":
    required=[g+k for g in "BM" for k in ("check","plant","notes","fields","prose")]+["Bcomments"]
    emit(visits(receive(required)),sys.stdout)
