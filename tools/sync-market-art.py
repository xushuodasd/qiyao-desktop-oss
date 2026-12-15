"""Fetch the selected MIT-licensed Fluent illustrations and save lightweight local assets."""
from concurrent.futures import ThreadPoolExecutor
from io import BytesIO
from pathlib import Path
from urllib.parse import quote
from urllib.request import urlopen
from PIL import Image

ROOT = Path(__file__).resolve().parents[1] / 'web' / 'extensions' / 'art'
REVISION = '1ffb34c752ecf5d402f04cfb4b392c77f57c54bc'
BASE = 'https://raw.githubusercontent.com/microsoft/fluentui-emoji/' + REVISION + '/'
IMAGES = {
    'team-weekly':'Chart increasing', 'csv-audit':'Abacus', 'crossref-search':'Books', 'cloudflare-docs':'Cloud',
    'xhs-note':'Camera', 'brand-calendar':'Spiral calendar', 'wechat-article':'Newspaper', 'social-repurpose':'Satellite antenna',
    'novel-scene':'Clapper board', 'fiction-outline':'Open book', 'short-video':'Movie camera', 'podcast':'Studio microphone',
    'livestream':'Television', 'powerpoint':'Bar chart', 'html-slides':'Desktop computer', 'note-cover':'Framed picture',
    'hyperframes':'Film frames', 'remotion':'Film projector', 'editorial-plan':'Pushpin', 'ad-copy':'Megaphone',
    'landing-page':'Globe with meridians', 'copy-edit':'Fountain pen', 'email-sequence':'Postbox', 'launch-plan':'Rocket',
    'sales-kit':'Toolbox', 'prd':'Bookmark tabs', 'user-stories':'Check mark button', 'release-notes':'Rolled-up newspaper',
    'interview':'Headphone', 'research-synthesis':'Card file box', 'retrospective':'Spiral notepad',
    'survey':'Ballot box with ballot', 'roadmap':'World map', 'prioritization-frameworks':'Balance scale',
    'stakeholder-map':'Busts in silhouette', 'test-scenarios':'Test tube', 'value-proposition':'Puzzle piece',
    'find-skills':'Compass', 'oc-github':'File folder', 'oc-notion':'Notebook', 'oc-feishu':'Page facing up',
    'oc-gmail':'Envelope', 'oc-hackernews':'Radio',
}
def download(pair):
    key, name = pair
    filename = name.lower().replace(' ', '_') + '_3d.png'
    with urlopen(BASE + quote('assets/' + name + '/3D/' + filename), timeout=35) as response:
        with Image.open(BytesIO(response.read())) as img:
            img.thumbnail((144,144), Image.Resampling.LANCZOS)
            img.save(ROOT / (key + '.webp'), 'WEBP', quality=90, method=6)

if __name__ == '__main__':
    ROOT.mkdir(parents=True,exist_ok=True)
    with urlopen(BASE+'LICENSE', timeout=35) as response:
        (ROOT/'LICENSE').write_bytes(response.read())
    with ThreadPoolExecutor(7) as pool:
        list(pool.map(download, IMAGES.items()))
    print('Saved',len(IMAGES),'illustrations.')
