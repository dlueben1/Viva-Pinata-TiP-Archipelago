from typing import TYPE_CHECKING
from rule_builder.rules import Has, CanReachLocation
from ...items import TIPItem
from ...locations import TIPLocation

if TYPE_CHECKING:
    from ...world import TIPWorld


def create_bart_events(world: "TIPWorld") -> None:
    garden = world.get_region("Garden")

    garden.add_event(
        location_name="Unlock Bart",
        item_name="Bart the Tinkerer",
        rule=CanReachLocation("Reach Gardener Level 7"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Tinker Milk into Cheese",
        item_name="Cheese",
        rule=Has("Milk") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Tinker Bread into Sandwich",
        item_name="Sandwich",
        rule=Has("Bread") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Tinker Blackberries into Blackberry Jam",
        item_name="Blackberry Jam",
        rule=Has("Blackberry Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    garden.add_event(
        location_name="Tinker Bone into Jelly",
        item_name="Jelly",
        rule=Has("Bone") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Banana Split from Banana Seeds
    garden.add_event(
        location_name="Tinker Banana into Banana Split",
        item_name="Banana Split",
        rule=Has("Banana Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Medicine from Honey
    garden.add_event(
        location_name="Tinker Honey into Medicine",
        item_name="Medicine",
        rule=Has("Honey") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Stew from Turnip Seeds
    garden.add_event(
        location_name="Tinker Turnips into Stew",
        item_name="Stew",
        rule=Has("Turnip Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Cheesecake from Cheese
    garden.add_event(
        location_name="Tinker Cheese into Cheesecake",
        item_name="Cheesecake",
        rule=Has("Cheese") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Garlic Butter from Garlic Seeds
    garden.add_event(
        location_name="Tinker Garlic into Garlic Butter",
        item_name="Garlic Butter",
        rule=Has("Garlic Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Air Fresheners from Fir Seeds
    garden.add_event(
        location_name="Tinker Fir Seeds into Air Fresheners",
        item_name="Air Fresheners",
        rule=Has("Fir Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Coffee from Acorn Seeds
    garden.add_event(
        location_name="Tinker Acorns into Coffee",
        item_name="Coffee",
        rule=Has("Oak Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Peanut Butter from Monkeynut Seeds
    garden.add_event(
        location_name="Tinker Monkeynuts into Peanut Butter",
        item_name="Peanut Butter",
        rule=Has("Monkeynut Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Marmalade from Orange Seeds
    garden.add_event(
        location_name="Tinker Oranges into Marmalade",
        item_name="Marmalade",
        rule=Has("Orange Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Muffins from Blueberry Seeds
    garden.add_event(
        location_name="Tinker Blueberries into Muffins",
        item_name="Muffins",
        rule=Has("Blueberry Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Rainbow Gem from Gem Seeds
    garden.add_event(
        location_name="Tinker Gem Seeds into Rainbow Gem",
        item_name="Rainbow Gem",
        rule=Has("Gem Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Mushroom from Toadstool Seeds
    garden.add_event(
        location_name="Tinker Toadstools into Mushroom",
        item_name="Mushroom",
        rule=Has("Toadstool Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Coconut Macaroons from Coconuts
    garden.add_event(
        location_name="Tinker Coconuts into Coconut Macaroons",
        item_name="Coconut Macaroons",
        rule=Has("Palm Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Jack 'o' Lanterns from Pumpkin Seeds
    garden.add_event(
        location_name="Tinker Pumpkins into Jack 'o' Lanterns",
        item_name="Jack 'o' Lantern",
        rule=Has("Pumpkin Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Gooseberry Fool from Gooseberry Seeds
    garden.add_event(
        location_name="Tinker Gooseberries into Gooseberry Fool",
        item_name="Gooseberry Fool",
        rule=Has("Gooseberry Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Toffee Apple from Apple Seeds
    garden.add_event(
        location_name="Tinker Apples into Toffee Apple",
        item_name="Toffee Apple",
        rule=Has("Apple Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Horseradish from Radish Seeds
    garden.add_event(
        location_name="Tinker Radishes into Horseradish",
        item_name="Horseradish",
        rule=Has("Radish Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Carrot Cake from Carrot Seeds
    garden.add_event(
        location_name="Tinker Carrots into Carrot Cake",
        item_name="Carrot Cake",
        rule=Has("Carrot Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Pea Soup from Pea Seeds
    garden.add_event(
        location_name="Tinker Peas into Pea Soup",
        item_name="Pea Soup",
        rule=Has("Pea Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )

    # Figgy Pudding from Holly Berry Seeds
    garden.add_event(
        location_name="Tinker Holly Berries into Figgy Pudding",
        item_name="Figgy Pudding",
        rule=Has("Holly Berry Seeds") & Has("Bart the Tinkerer"),
        location_type=TIPLocation,
        item_type=TIPItem,
    )
