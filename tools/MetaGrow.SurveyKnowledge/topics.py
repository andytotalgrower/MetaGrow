"""Shared, explicit indexing terms. A topic match is never a diagnosis."""
import re

# Keep full words for near neighbours (e.g. spider vs spider mite and hand vs finger count).
_terms = {
    "banana weevil borer": r"bwb|banana weevil borers?|weevil borers?|banana weevils?",
    "tunnelling": r"tunnels?|tunnell?ing", "grub": r"grubs?|larvae?|larval",
    "Sigatoka": r"sigatoka|sigatoka leaf spot|yellow sigatoka|leaf spot|leaf disease",
    "visible spot": r"visible (?:leaf )?spots?|visible spotting",
    "bunch initiation": r"bip|bunch (?:initiation|initiating)|initiat(?:ed|ing) bunches",
    "nurse suckers": r"ns|nurse[- ]?sucker\w*", "ratoon": r"ratoons?",
    "bunch size": r"bunch (?:size|weight)|(?:bigger|large|better|smaller|good) bunches|hands?|hand count",
    "finger counts": r"finger (?:counts?|numbers?)|number of fingers|fingers per hand",
    "finger length": r"finger (?:length|size)|(?:long|short) fingers",
    "leaf emergence": r"ler|leaf emergence|leaves per (?:seven days|week)",
    "stem decay": r"stem (?:decay|rot)", "scab moth": r"scab moths?", "speckle": r"speckle",
    "nematodes": r"nematodes?", "rust thrips": r"rust thrips?|brt", "thrips": r"(?<!rust )thrips?|scirtothrips",
    "tea red spider mite": r"trsm|tea[- ]red spider mites?",
    "red spider mite": r"(?<!tea )(?<!tea-)red spider(?: mites?)?|rsm",
    "rust mite": r"rust mites?", "broad mite": r"broad mites?", "erinose mite": r"erinose (?:mite|mites)",
    "two spotted mite": r"two[- ]spotted mites?|tsm",
    "Monolepta": r"monolepta|mono(?= (?:damage|swarm|beetle))",
    "fruit fly": r"qff|fruit ?fl(?:y|ies)", "spotting bug": r"fsb|bsb|spotting bugs?",
    "spined citrus bug": r"spined citrus bugs?|scb", "fruit piercing moth":r"fruit piercing moths?",
    "looper": r"loopers?", "flatids": r"flatids?", "mealybug": r"mealy ?bugs?",
    "scale": r"scale(?:s)?", "leafminer": r"leaf ?miners?", "aphids": r"aphids?",
    "whitefly": r"white ?fl(?:y|ies)|slwf", "jassid": r"jassids?",
    "nutborer": r"nut ?borers?|mnb", "pinhole borer":r"pinhole borers?|hyp[ot]+henemus",
    "coccid": r"felted coccids?|mfc", "helicoverpa":r"heliothis|helicoverpa|helios?",
    "caterpillar": r"caterpillars?", "seed weevil":r"seed weevils?",
    "rat damage":r"rats?|rat damage", "spiders":r"spiders?(?! mites?)",
    "beneficials":r"beneficials?|predators?|predatory|lacewings?|assassin bugs?|stethorus|ladybirds?|parasitism|cryptolaemus",
    "husk spot":r"husk ?spot", "black spot": r"black ?spot", "anthracnose":r"anthracnose",
    "Alternaria":r"alternaria", "EBS":r"ebs", "mildew":r"(?:powdery |downy )?mildew",
    "phytophthora":r"phytophthora", "disease":r"disease(?:s)?", "pests":r"pests?",
    "irrigation": r"irrigat\w*|drippers?|sprinklers?|risers?", "drainage":r"drains?|drainage|water ?log\w*|pooling",
    "moisture":r"moist\w*|wet|drier|dry|damp|water stress\w*", "humidity":r"humid\w*",
    "rain":r"rain(?:fall|ing|s)?", "tree health":r"tree health|healthy|sick|dying|tree death|trees (?:look|are looking) good|good health",
    "leaf colour": r"(?:leaf|tree) colou?r|pale|yellowing|yellow trees?",
    "canopy":r"canop\w*|vigou?r|leaf width", "roots":r"roots?|root growth|proteoid",
    "fruit drop":r"(?:fruit|nut) ?drop|fallen nut\w*|dropping|dropped fruit",
    "leaf drop":r"leaf ?drop", "flush":r"flush\w*|leaf growth|new growth", "fruit set":r"fruit ?set|setting (?:fruit|nuts?)|crop load",
    "flowering":r"flower\w*|blossom\w*", "harvest":r"ready to pick|pick(?:ed|ing)|harvest\w*|matur\w*",
    "sunburn":r"sun ?burn\w*", "hail":r"hail", "fruit size":r"fruit size|small fruit|size fruit|undersize",
    "boron":r"boron", "calcium":r"calcium", "manganese":r"manganese", "deficiency":r"def(?:icien\w*)?",
    "phosphorus":r"phosphor\w*", "potassium":r"potassium", "nitrogen":r"nitrogen", "weeds":r"weed\w*|nightshade|vines",
    "below graft":r"below (?:the )?grafts?", "rind":r"thick rind|rind thickness"
}
_patterns = {k: re.compile(r"\b(?:" + v + r")\b", re.I) for k, v in _terms.items()}
_decision = re.compile(r"\b(?:spray\w*|appl\w*|treat\w*|program\w*|recommend\w*|suggest\w*|bait\w*|fertig\w*|inject\w*|drench\w*|dose\w*|rates?|must|should|need\w*|control\w*|use|increase hours|kg|ha|ml|litres?)\b|/ha", re.I)
_negative = re.compile(r"\b(?:no|none|not|nil|without|absent|clean|free of|nothing)\b", re.I)

def topics(sentence):
    result = {k for k, p in _patterns.items() if p.search(sentence)}
    if re.search(r"\bCa\b", sentence):
        result.add("calcium")
    if re.search(r"\bMn\b", sentence):
        result.add("manganese")
    if re.search(r"\b(?:Ca (?:or )?B|B def)\b", sentence):
        result.add("boron")
    return result

def character(sentence):
    # A lexical flag is useful for filtering. It does not resolve the scope of negation.
    if _decision.search(sentence):
        return "decision"
    if _negative.search(sentence):
        return "negative"
    if re.search(r"\b(?:maybe|may|possible|probably|likely|suspect\w*|appears?|think|caused|deficiency)\b|\?", sentence, re.I):
        return "interpretation"
    return "observation"

# Quote only complete, simple observational sentences. Unrecognised words, initials, contact
# details, quantities, block labels, management and mixed statements stay out of the quote pool.
_words = set("""a an and all almost also although are as at any after above across about around away
back been being before below both block blocks bottom but by came can coming crop crops current currently
day depth did do down during each early end even every except few first for from further good great
had has have high higher highest in into is it its last later less little looking looks lot low lower lowest
main many minimal more most much new next no none not now of off old on only or other out over overall
part past particularly present previous previously quite rather really recent recently remains remain same
seen see showing slightly small some still than that the their there these this those though through throughout
time to top under up very was were where which while with within without year yet yellow green young
activity active amount average better bigger colour color condition damage damaged dead decline declined
development developing dry drier damp wet moisture enough excellent fresh healthy improving improved
increase increased increasing issue levels light little live living numbers number odd older problems
recorded reduced sections section significant signs sites size stage strong trees tree visit visits well
worse fruit fruits nut nuts flower flowering set setting flush flushing leaves leaf canopy growth vigour
drop dropping dropped fallen bunch bunches initiation initiating finger fingers length width hands
plants plant growth ratoon nurse sucker suckers stems stem roots root row rows inter interrow middle
soil water rain pest pests disease diseases insects pressure population populations damage feeding
larvae larva eggs grub grubs tunnels tunnelling damage moth scab banana borer weevil rust thrip thrips
mite mites spider spiders red tea spot sigatoka lesion lesions visible spots citrus spotted black
scale fly flies flatids mealybug aphids bugs bug spotting beneficials looper loopers anthracnose
husk leafminer monolepta beetles beetle swarm swarms stings old flowering crop orchards orchard
avocados avocado mangoes mangos lychees limes lemons macadamias health fallen fruitlets late
harvest picking ready pick look lower small older inside outside shallow season sunny wet dry
weather mild cool hot warm changing change plentiful flowers soil yellowing colour soft hard
green stems water depth sunburn last survey normal variety branches branch noted found general
getting starting coming has since clear excellent fewer few enough well remains has fruitset
bunched unbunched majority initiation currently active clean light tip tips across continued
around full irrigation dropping delayed moderate naturally starting continuing primary good
down little adequate several large portion great leaflets typically thus during including third
tender newly emerging minimal widespread occurring place fairly through just odd bit sighted""".split())

def quotation(sentence):
    words = sentence.lower().split()
    if not 4 <= len(words) <= 27 or not re.fullmatch(r"[A-Za-z ,]+[.]", sentence):
        return False
    # Allow sentence capitalisation only. This also removes most names that double as nouns.
    return (not re.search(r"[A-Z]", sentence[1:]) and character(sentence) == "observation"
            and all(w.strip(",.") in _words for w in words))

def sentences(text):
    for line in re.split(r"[\r\n]+|(?<=[.!?])\s+", text or ""):
        clean = " ".join(line.split())
        if clean:
            yield clean

def numeric_topics(family, row):
    if family == "M":
        return topics(row["label"])
    fields = {"se":"Sigatoka","ypc":"visible spot","bpc":"visible spot","ler":"leaf emergence",
              "stem":"stem decay","mite":"red spider mite","speck":"speckle","moisture":"moisture",
              "prod":"bunch size","topHand":"finger counts","bottomHand":"finger counts",
              "scab":"scab moth","tunnel":"tunnelling","larvae":"grub","roots":"nematodes"}
    found = {label for field,label in fields.items() if (row.get(field) or 0)>0}
    if row.get("rt") in ("P","M"):
        found.add("rust thrips")
    return found
