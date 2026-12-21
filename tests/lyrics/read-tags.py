import pathlib
import sys

from mutagen.mp3 import MP3

p = pathlib.Path(sys.argv[1]) / 'Chanson.mp3'
mp3 = MP3(p)
assert 4.9 <= mp3.info.length <= 5.2, mp3.info.length
plain, = mp3.tags.getall('USLT')
assert plain.text == 'Été à Paris\n¿Dónde estás?', repr(plain.text)
synced, = mp3.tags.getall('SYLT')
assert (synced.format, synced.type) == (2, 1), synced
assert [(text.removeprefix('\n'), time) for text, time in synced.text] == [
    ('Été à Paris', 250), ('Été à Paris', 1350), ('¿Dónde estás?', 3150),
], synced.text
print('OK : MP3 décodable de 5 s, paroles Unicode USLT et trois horodatages SYLT relus avec Mutagen')
