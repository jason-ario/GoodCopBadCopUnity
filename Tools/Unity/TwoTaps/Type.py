"""Spoken caption boundaries in frames on the 30 fps master."""
ROWS = """0 IN 4 THIS 9 TOWN
27 EVERYBODY
40 CAN 43 SEE 48 THE
52 MONSTERS
77 EXCEPT
87 ME
107 SO 111 OF 114 COURSE
121 THEY 124 PUT 128 ME
134 IN 137 CHARGE 144 OF 147 THE
150 CHECKPOINT
184 GROWING 194 UP
203 MY 207 SISTER
216 AND 218 I 221 HAD 224 A
228 CODE
249 ONE 256 TAP
269 HUMAN
289 TWO 297 TAPS
310 MONSTER
338 I 341 TAUGHT 346 IT 349 TO
351 MY 355 PARTNER
376 TONIGHT
393 MY 398 SISTER
406 CAME 411 RUNNING
418 UP 422 TO 424 THE 427 GATE
444 HE 448 TAPPED
460 ONCE
474 BUT 478 WHEN 482 I 484 TRIED
490 TO 492 LET 496 HER 500 IN
503 SHE 510 SHOOK
516 HER 519 HEAD
536 SHE 542 POINTED
552 AT 556 MY 560 PARTNER
575 THEN 581 SHE
587 DID 592 THIS
601"""
def srtmark(frame):
    ms=round(frame*1000/30)
    return f'00:00:{ms//1000:02},{ms%1000:03}'

def captions(interval,out):
    lines=[line.split() for line in ROWS.splitlines()]
    srt=[]; track=[]
    for index,(line,nxt) in enumerate(zip(lines,lines[1:])):
        words=line[1::2]; fr=[int(a) for a in line[::2]]+[int(nxt[0])]
        assert all(a<b for a,b in zip(fr,fr[1:]))
        phrase=' '.join(words)
        srt.append(f"{index+1}\n{srtmark(fr[0])} --> {srtmark(fr[-1])}\n{phrase}\n")
        size=128
        if len(phrase)>=13: size=116
        if len(words)==1 and len(phrase)<=8: size=145
        if phrase=='ME': size=168
        y=1442 if fr[0]<140 else 1470
        # Keep stamps and the index fingertip clear on the wider window shots.
        if fr[0] in (134,150,393,406,418): y=1348
        for j,(start,end) in enumerate(zip(fr,fr[1:])):
            color={'MONSTER':'4149FF','MONSTERS':'4149FF','HUMAN':'73FF76'}.get(words[j],'35EBFF')
            if phrase=='EXCEPT': color='FFFFFF'
            txt=' '.join((r"{\1c&H"+(color if k==j else 'FFFFFF')+r"&}"+w) for k,w in enumerate(words))
            move=r"\fscx100\fscy92\t(0,61,\fscx113\fscy105)\t(61,125,\fscx108\fscy100)" if j==0 else ""
            if phrase=='ME':
                move=r"\fscx115\fscy109\t(0,112,\fscx108\fscy100)"
            tag=rf"{{\pos(525,{y})\fs{size}"+move+"}"
            track.append(interval(start,end,tag+txt,2))
    (out/'Two-Taps.srt').write_text('\n'.join(srt))
    return ''.join(track)
