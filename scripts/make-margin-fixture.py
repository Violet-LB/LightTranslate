"""Offline, deterministic fixtures for the WPF PDF reader. All examples are invented."""
from reportlab.pdfgen import canvas
from reportlab.lib.colors import HexColor
from reportlab.pdfbase.pdfmetrics import stringWidth
from pathlib import Path
import math
def page_title(c,n):
    c.setFillColor(HexColor('#313943'))
    c.setFont('Times-Roman',7)
    c.drawString(49,762,'RESEARCH READING NOTES     /     A SIMULATED EXAMPLE FOR TEACHING')
    c.drawRightString(563,762,str(n))
    c.setFillColor(HexColor('#1c2632'))
def line(c,x,y,t,font='Times-Roman',pt=10):
    c.setFont(font,pt)
    c.drawString(x,y,t)
def center(c,x,y,t,font='Times-Roman',pt=10):
    c.setFont(font,pt)
    c.drawCentredString(x,y,t)
def prose(c,x,y,t,font='Times-Roman',pt=10,lead=12,w=251,indent=10):
    words=t.split()
    while words:
        a=[]
        while words and (not a or stringWidth(' '.join(a+[words[0]]),font,pt)<=w-indent):
            a.append(words.pop(0))
        words_in_line=' '.join(a)
        extra=(w-indent-stringWidth(words_in_line,font,pt))/max(1,len(a)-1) if words else 0
        draw=c.beginText(x+indent,y);draw.setFont(font,pt);draw.setWordSpace(extra)
        draw.textOut(words_in_line);draw.setWordSpace(0);c.drawText(draw)
        y-=lead;indent=0
    return y
folder=Path('tests/assets');folder.mkdir(exist_ok=True,parents=True)
c=canvas.Canvas(str(folder/'paper-margins.pdf'),pagesize=(612,792),invariant=1,pageCompression=1)
c.setTitle('When Accuracy Hides the Differences')
page_title(c,1)
center(c,306,716,'When Accuracy Hides the Differences:',pt=22)
center(c,306,690,'Reading a Confusion Matrix',pt=22)
center(c,306,660,'Alex Lee, Morgan Chen, and Taylor Wu',pt=12)
center(c,306,645,'Teaching Example     /     Illustrative data only','Times-Italic',9)
abstract='Abstract' + chr(8212) + ('Two classifiers can achieve the same accuracy while making very different errors. We construct a small example with 100 observations, including ten positives. The first classifier predicts every case as negative. The second classifier identifies eight positives and incorrectly flags eight negatives. Both models reach 90% accuracy. Their recall differs by 80 percentage points. The example demonstrates why aggregate scores should be read together with the class distribution and the underlying counts. We use the original confusion matrix to check each denominator and compare the two decision rules. No empirical performance claim is made.')
y=prose(c,49,602,abstract,'Times-Bold',9,10)
y=prose(c,49,y-14,'Index Terms'+chr(8212)+'classification, precision, recall, class imbalance, evaluation.','Times-Italic',9,10)
center(c,174,y-15,'I. INTRODUCTION')
a='A score is only useful if its denominator is known. A reader who sees an accuracy of 90% might assume that a classifier recognizes almost all positive cases. That interpretation need not be correct. Figure 1 illustrates the difference between an average over all cases and a rate computed over the positive class alone.'
b='Consider a dataset where most examples are negative. Predicting the majority class yields a high aggregate score even when the classifier misses every positive sample. Accuracy by itself cannot distinguish a balanced set of mistakes from an extreme failure on one class.'
d='We separate the counts from their interpretation. Each observation appears in one cell of the confusion matrix. The rows represent predictions and the columns represent the true class. Reading the table in the other direction changes the denominator and may lead to the wrong conclusion.'
e='This teaching example uses fixed counts and a single decision threshold. The comparison does not establish that one method is preferable in every setting. The relative cost of missed detections and false alarms should be stated before selecting a threshold.'
for t in (a,b,d,e): y=prose(c,49,y-33 if t==a else y,t)
c.setStrokeColor(HexColor('#747f8d'));c.setLineWidth(.55);c.line(49,99,186,99)
prose(c,49,85,'This work is a teaching exercise. The authors and study are fictional. All values are simulated.','Times-Roman',8,9)
c.setLineWidth(.5)
c.setStrokeColor(HexColor('#b9c8d5'));c.setFillColor(HexColor('#fafbfc'))
c.rect(312,460,251,148,stroke=1,fill=1)
c.setFillColor(HexColor('#273d55'))
line(c,325,588,'Performance by metric','Helvetica-Bold',10)
line(c,327,536,'Accuracy','Helvetica',8);line(c,327,481,'Recall','Helvetica',8)
for y,x,color,label in [(560,130,'#245681','90%'),(543,130,'#b54e30','90%'),(505,0,'#245681','0%'),(488,115.5,'#b54e30','80%')]:
    c.setFillColor(HexColor(color));c.rect(387,y,x,8,fill=1,stroke=0)
    line(c,371,y+1,'A' if color=='#245681' else 'B','Helvetica',8)
    line(c,394+x,y+1,label,'Helvetica',8)
c.setFillColor(HexColor('#1c2632'))
y=prose(c,312,443,'Fig. 1. Two models have identical accuracy but different recall. The upper bars show accuracy. The lower bars show the proportion of positives identified by each model.','Times-Roman',8,9,indent=0)
center(c,437,y-16,'II. METHOD')
line(c,312,y-32,'A. Choice of denominator','Times-Italic')
t='Recall is the fraction of actual positives that the model detects. Its denominator counts true positives and false negatives. Precision uses predicted positives instead. An empty set of predicted positives therefore requires special care when reporting precision.'
y=prose(c,312,y-48,t)
y=prose(c,312,y,'In our example, model A makes no positive predictions, while model B makes sixteen. Both models classify ninety cases correctly. Only the second identifies any of the ten positive cases.')
line(c,312,y-12,'B. A check on the counts','Times-Italic')
y=prose(c,312,y-28,'Table I gives the complete counts. Reconstructing the totals verifies that both rows correspond to the same population. It also makes clear which errors contribute to the observed performance.')
c.showPage()
page_title(c,2)
center(c,306,730,'TABLE I','Times-Roman',8)
center(c,306,720,'COUNTS FOR TWO SIMULATED CLASSIFIERS ON THE SAME 100 OBSERVATIONS','Times-Roman',8)
for yy in [710,690,648]:c.line(65,yy,547,yy)
for yy,row in [(697,['Model','TP','FP','TN','FN','Accuracy','Recall']),(675,['A','0','0','90','10','90%','0%']),(656,['B','8','8','82','2','90%','80%'])]:
    for i,s in enumerate(row):center(c,85+i*71,yy,s,'Times-Bold' if yy==697 else 'Times-Roman',9)
for x,head,content in [(49,'III. RESULTS',[a,d,b]),(312,'IV. DISCUSSION',[e,b,a])]:
    center(c,x+125,620,head)
    y=603
    for t in content:y=prose(c,x,y,t)
c.showPage()
page_title(c,3)
center(c,306,718,'Appendix: a single-column example','Times-Bold',16)
y=682
for para in [a,b,d,e,t,a,b,d,e]:
    y=prose(c,68,y,para,pt=11,lead=14,w=476)-12
c.showPage()
c.save()
