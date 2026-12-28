import json
import unittest
from decimal import Decimal as D
from study import ENTRY


class Controls(unittest.TestCase):
    def test_default(self):
        from controls import portable
        doc = json.loads((ENTRY/'strategy.json').read_text())
        self.assertEqual(doc, portable())
        nodes = {n['id']: n for n in doc['nodes']}
        self.assertEqual(nodes['rest']['params']['bars'], 1440)
        edges = {(e['from'], e['to']) for e in doc['edges']}
        self.assertEqual([a for a,b in edges if b=='enter:trigger'], ['admit:out'])
        self.assertIn(('first:out', 'safe:a'), edges)
        self.assertIn(('day:high', 'room:value'), edges)
        self.assertIn(('bars:close', 'room:reference'), edges)

    def test_limit_only_changes_order(self):
        from controls import limit_bid, portable
        original = portable(rest=False)
        bid = limit_bid("BTC")
        node = next(n for n in bid["nodes"] if n["id"]=="enter")
        settings = node["params"]
        self.assertEqual(settings.pop("offset"), {"unit":"percent", "value":"0.2"})
        self.assertEqual(settings.pop("cancelAfterBars"), 30)
        self.assertEqual(settings["orderType"], "limit")
        settings["orderType"] = "market"
        self.assertEqual(bid, original)

    def test_fee_boundary(self):
        from controls import covers
        self.assertFalse(covers(D('100.2499'), D('100')))
        self.assertTrue(covers(D('100.25'), D('100')))
        self.assertFalse(covers(D('100.25'), D('100'), D('20')))

    def test_baseline_is_separate(self):
        from research import strategy, BASE
        doc = strategy("BTC", BASE)
        self.assertNotEqual([n['id'] for n in doc['nodes']],
                            [n['id'] for n in json.loads((ENTRY/'strategy.json').read_text())['nodes']])
        self.assertIn({'from':'first:out', 'to':'enter:trigger'}, doc['edges'])


if __name__ == '__main__':
    unittest.main()
