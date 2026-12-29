"""Regression cases for the free-prose review flags."""
import unittest

from check import grounding


def flags(sentence):
    fact = dict(id="F1", date="2 Jugust 5501", text="Venom Gang sent 7 warriors to Ford.")
    return grounding(dict(title="", text=sentence), [fact])


class ProseChecks(unittest.TestCase):
    def test_number_words(self):
        self.assertEqual(flags("Seven warriors came."), [])
        self.assertIn("number: 8", flags("Eight warriors came."))
        fact = dict(id="F1", date="2 Jugust 5501", text="27 warriors came.")
        self.assertEqual(grounding(dict(title="", text="Twenty-seven warriors came."), [fact]), [])

    def test_date_before_name(self):
        self.assertEqual(flags("On 2 Jugust Venom Gang came."), [])
        self.assertIn("name: Venom Ford", flags("On 2 Jugust Venom Ford came."))

    def test_march_verb(self):
        self.assertEqual(flags("They march on Ford."), [])
        self.assertIn("date: 7 march", flags("On 7 March they came."))

    def test_initial_capital(self):
        self.assertEqual(flags("Warriors came. Elsewhere Venom Gang waited."), [])
        self.assertIn("name: Marlowe", flags("Marlowe came."))
