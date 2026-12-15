import unittest

from recognize_voice import filename_text, audio_chunks


class RecognizedNameTests(unittest.TestCase):
    def test_long_audio_is_chunked_with_overlap(self):
        self.assertEqual(list(audio_chunks(620)), [(0, 301, 0, 300), (299, 302, 300, 600), (599, 21, 600, 620)])
        self.assertEqual(list(audio_chunks(10)), [(0, 10, 0, 10)])
    def test_transliteration_remains_default(self):
        self.assertEqual(filename_text("Привет, мир! Ёж."), "privet_mir_yozh")
        self.assertEqual(filename_text("Ça va? L'été!"), "ca_va_l_ete")
        self.assertEqual(filename_text("Їжак, є ґанок та ірис"), "yizhak_ye_ganok_ta_iris")
        self.assertEqual(filename_text("你好，世界!"), "你好_世界")

    def test_original_alphabet_and_accents_are_preserved(self):
        self.assertEqual(filename_text("Привет, мир! Ёж.", False), "Привет_мир_Ёж")
        self.assertEqual(filename_text("Ça va? L'été!", False), "Ça_va_L_été")
        self.assertEqual(filename_text("你好，世界!", False), "你好_世界")
        self.assertEqual(filename_text("cafe\u0301", False), "café")

    def test_invalid_characters_and_empty_text(self):
        self.assertEqual(filename_text('hello / world: "yes"?', False), "hello_world_yes")
        self.assertEqual(filename_text("...?", False), "")
        self.assertEqual(len(filename_text("я" * 120, False)), 90)


if __name__ == "__main__":
    unittest.main()
