"""Final sentence-level rules shared by local retrieval and outbound review."""
import re

_reject = re.compile(
    r"(?i)^\s*(?:increase|reduce|change|remove|check|consider|apply|take|continue|add|bring|irrigate|now|boron down)\b"
    r"|\b(?:spray\w*|triazole|mancozeb|setbest|program\w*|doses?|treat\w*|fertili\w*|inject\w*|bait\w*|kg|ha|ml)\b"
    r"|\b(?:block[s]?|green|roadside of|in|nut)\s+\d|\b\d+\s*(?:limes?|lemons?|budding)\b"
    r"|\d+[a-z]\b|^\d+-|@|https?|\d{4,}")
def suitable(text):
    return not _reject.search(text) and not text.rstrip().endswith(",")
