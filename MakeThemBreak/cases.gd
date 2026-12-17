extends RefCounted

const MOVES = ["Hear them out", "Offer coffee", "Show evidence", "Slam the desk", "Crank the AC", "Play hold music", "Bring in the duck", "Praise their craft", "Call their mum", "Threaten paperwork", "Offer a deal", "Awkward silence"]
const REBUFFS = [
	"That's a lovely listening face. Very symmetrical.",
	"I've had enough coffee to hear colors.",
	"That's a photocopy of a photocopy.",
	"Careful. That desk is a rental.",
	"Does the city know you're cooling the whole street?",
	"I'm number four in the queue. I can wait.",
	"That duck's wearing a wire.",
	"Flattery? From someone in those shoes?",
	"She'll just ask if you've eaten.",
	"I brought my own pen.",
	"Throw in dental and we'll talk.",
	"…Are we both getting paid for this?"
]
const LEADS = [
	["I could really use a pick-me-up.", "Will you just listen?", "Give me a second to think."],
	["Show me what you found.", "You have to admit it's beautiful.", "I'm done filling out forms."],
	["Is it warm in here?", "Whatever you do, no elevator jazz.", "Does my mum know I'm here?"],
	["Keep your hands off that desk.", "Who else did you bring in?", "What can you offer me?"],
	["I just need someone to listen.", "Please. Just a moment of quiet."]
]
const FILES = [
	["Len Pickle", "The midnight heist", "A street sweeper vanished at 2 AM. Len drove it home at walking speed.", "Night janitor. Three shifts without sleep. Collects diner mugs. Nobody ever asks about his day.", [1,0,11], ["Two sugars. Oh. You remembered.", "It started with one dirty street…", "Okay. I'll fill the silence."], "I stole the sweeper. I wanted to clean up my act."],
	["Doris Pike", "Death by a thousand stamps", "Someone sold 600 counterfeit parking permits. Each comes with a tiny portrait of the mayor.", "Retired engraver. Signs every forgery. Keeps a scrapbook of bad reviews.", [2,7,9], ["You found the watermark?", "Finally, someone appreciates line work.", "Triplicate? My wrist!"], "I printed the permits. The mayor's real chin is much smaller."],
	["Vic Velvet", "A very cold case", "The skating rink melted during a wedding. One swan is still missing.", "Disgraced rink DJ. Hates drafts. Still lives with his mum. She thinks he's a dentist.", [4,5,8], ["Is that a breeze?", "That's my demo tape! Turn it off!", "Don't tell her about the turntables!"], "I unplugged the chiller for my fog machine. The swan took a cab."],
	["Frank Bell", "Fowl play", "All the witnesses at a bank robbery heard quacking. The vault was full of bathwater.", "Amateur hypnotist. Flinches at sudden noises. Banned from three ponds. Wants immunity.", [3,6,10], ["Yikes! Do that again and I'll bark.", "Sergeant Quackers? You turned on me?", "Fine. Leave the duck out of it."], "I robbed the bank. The duck was just the getaway driver."],
	["Bea Crumb", "The last supper club", "Every cake at a funeral went missing. Guests found a single fork and a handwritten apology.", "Competitive eater. Feels awful about the whole thing. Needs a sympathetic ear and time to think.", [0,11], ["You actually get it.", "I've been holding this in for days."], "I ate all nine. It was what he would have wanted. Probably."]
]
var index := 0
var step := 0
var misses := 0
var total := 0
var bonus := 0
var last_officer := -1
var assists := 0

func file() -> Array:
	return FILES[index]

func act(move:int, officer:int) -> String:
	if bonus > 0:
		return ""
	if move != file()[4][step]:
		misses += 1
		return LEADS[index][step] if misses % 3 == 0 else REBUFFS[move]
	if last_officer >= 0 and officer != last_officer:
		assists += 1
	last_officer = officer
	step += 1
	if step == file()[4].size():
		bonus = maxi(100, 500 - 40 * misses) + 75 * assists
		total += bonus
		return file()[6]
	return file()[5][step-1]

func advance():
	if bonus == 0:
		return
	index += 1
	if index == FILES.size():
		index = 0
		total = 0
	step = 0
	misses = 0
	assists = 0
	last_officer = -1
	bonus = 0
