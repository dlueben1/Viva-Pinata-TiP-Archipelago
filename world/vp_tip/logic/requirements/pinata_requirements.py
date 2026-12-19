from ..xp import GardenerLevel
from rule_builder.rules import Has, And, Or, CanReachLocation, HasGroupUnique, HasGroup
from ...data import pinata_names, sour_species
from ..helpers import (
    Ownable,
    append_rule,
    get_home_blueprint_name,
    merge_rules,
    HaveFruit,
    HaveTourOfSour,
)


def get_pinata_requirement_rules(world, options):
    """Update the logic ruleset with what it takes to reach different milestones with each Pinata"""

    arocknid = {
        "Arocknid (Visit)": (Ownable("Taffly") | Ownable("Raisant")) & GardenerLevel(6),
        "Arocknid (Romance)": Ownable("Buzzlegum"),
        "Arocknid (Variant #1)": Has("Bluebell Seeds"),
        "Arocknid (Variant #2)": Has("Jack 'o' Lantern"),
        "Arocknid (Variant #3)": Has("Water Lily Flower"),
    }

    badgesicle = {
        "Badgesicle (Visit)": Has("Blackberry Seeds") & Ownable("Geckie"),
        "Badgesicle (Romance)": Has("Tulip Seeds") & Ownable("Lemmoning"),
        "Badgesicle (Variant #1)": Has("Bluebell Seeds"),
        "Badgesicle (Variant #2)": Has("Apple Seeds"),
        "Badgesicle (Variant #3)": Has("Water Lily Flower"),
    }

    barkbark = {
        "Barkbark (Visit)": Ownable("Kittyfloss") & Ownable("Buzzlegum"),
        "Barkbark (Resident)": Has("Bone") & Has("Jelly"),
        "Barkbark (Romance)": Has("Spiked Collar"),
        "Barkbark (Variant #1)": Has("Banana Split"),
        "Barkbark (Variant #2)": Has("Poison Ivy Seeds"),
        "Barkbark (Variant #3)": Has("Medicine"),
    }

    bispotti = {
        "Bispotti (Visit)": HasGroup("Seeds"),
        "Bispotti (Resident)": Has("Poppy Seeds"),
        "Bispotti (Romance)": Has("Daisy Seeds"),
        "Bispotti (Variant #1)": Has("Bluebell Seeds"),
        "Bispotti (Variant #2)": Has("Watercress Flower"),
        "Bispotti (Variant #3)": Has("Bread"),
    }

    black_flutterscotch = {
        "Black Flutterscotch (Resident)": Has("Tulip Seeds"),
        "Black Flutterscotch (Romance)": Has("Blackberry Seeds"),
    }

    blue_flutterscotch = {
        "Blue Flutterscotch (Resident)": Has("Bluebell Seeds"),
        "Blue Flutterscotch (Romance)": Has("Blueberry Bush Seeds"),
    }

    bonboon = {
        "Sour Bonboon (Visit)": GardenerLevel(37),
        # I think it's rare that a Syrupent could win this fight, so soft logic makes it Twingersnap and up
        "Bonboon (Resident)": Ownable("Twingersnap") | Ownable("Fourheads"),
        "Bonboon (Visit)": Ownable("Bonboon")
        & Has("Monkeynut Seeds")
        & Has("Banana Seeds"),
        "Bonboon (Romance)": Ownable("Jameleon"),
        "Bonboon (Variant #1)": Has("Orchid Seeds"),
        "Bonboon (Variant #2)": Has("Bluebell Seeds"),
        "Bonboon (Variant #3)": Has("Bird of Paradise Seeds"),
    }

    brown_flutterscotch = {
        "Brown Flutterscotch (Resident)": Has("Bullrush Flower"),
        "Brown Flutterscotch (Romance)": Has("Hazelnut Seeds"),
    }

    bunnycomb = {
        "Bunnycomb (Visit)": Has("Carrot Seeds"),
        "Bunnycomb (Romance)": Has("Radish Seeds"),
        "Bunnycomb (Variant #1)": Has("Gooseberry Seeds"),
        "Bunnycomb (Variant #2)": Has("Pumpkin Seeds"),
        "Bunnycomb (Variant #3)": Has("Water Lily Flower"),
    }

    buzzenge = {
        "Buzzenge (Visit)": Ownable("Candary"),
        "Buzzenge (Resident)": Ownable("Sparrowmint"),
        "Buzzenge (Romance)": Ownable("Pudgeon")
        & Ownable("Robean")
        & Ownable("Tartridge"),
        "Buzzenge (Variant #1)": Has("Medicine"),
        "Buzzenge (Variant #2)": Has("Bluebell Seeds"),
        "Buzzenge (Variant #3)": Has("Buttercup Seeds"),
    }

    buzzlegum = {
        "Buzzlegum (Visit)": Has("Sunflower Seeds"),
        "Buzzlegum (Romance)": Has("Buttercup Seeds") & Has("Tulip Seeds"),
        "Buzzlegum (Variant #1)": Has("Medicine"),
        "Buzzlegum (Variant #2)": Has("Gem Seeds"),
        "Buzzlegum (Variant #3)": Has("Venus Pinata Trap Seeds"),
    }

    camello = {
        "Camello (Visit)": GardenerLevel(15),
        "Camello (Resident)": Has("Coffee") & Has("Cactus Seeds") & Has("Sand"),
        "Camello (Romance)": Has("Coconut Macaroons")
        & Has("Cool Shades")
        & Has("Senor Sombrero"),
        "Camello (Variant #1)": Has("Water Lily Seeds"),
        "Camello (Variant #2)": Has("Jack 'o' Lantern"),
        "Camello (Variant #3)": Has("Bluebell Seeds"),
    }

    candary = {
        "Candary (Resident)": Ownable("Sparrowmint") & Has("Dandelion Seeds"),
        "Candary (Romance)": Ownable("Yellow Flutterscotch"),
        "Candary (Variant #1)": Has("Bluebell Seeds"),
        "Candary (Variant #2)": Has("Water Lily Seeds"),
        "Candary (Variant #3)": Has("Gooseberry Fool"),
    }

    cherrapin = {
        "Cherrapin (Visit)": Has("Ponds") & Has("Sand") & Has("Water Lily Seeds"),
        "Cherrapin (Romance)": Has("Belly-Splash Specials") & Ownable("Lickatoad"),
        "Cherrapin (Variant #1)": Has("Muffins"),
        "Cherrapin (Variant #2)": Has("Honey"),
        "Cherrapin (Variant #3)": Has("Gooseberry Seeds"),
    }

    chewnicorn = {
        "Chewnicorn (Visit)": CanReachLocation("Horstachio (Master Romancer)")
        & Has("Gem Seeds"),
        "Chewnicorn (Romance)": Has("Rainbow Gem"),
        "Chewnicorn (Variant #1)": Has("Bluebell Seeds"),
        "Chewnicorn (Variant #2)": Has("Water Lily Seeds"),
        "Chewnicorn (Variant #3)": Has("Corn Seeds"),
    }

    chippopotamus = {
        "Chippopotamus (Visit)": Has("Ponds")
        & (Has("Watercress Seeds") | Has("Water Lily Seeds") | Has("Bullrush Flower")),
        "Chippopotamus (Resident)": Has("Watercress Seeds")
        & Has("Water Lily Seeds")
        & Has("Bullrush Flower"),
        "Chippopotamus (Romance)": CanReachLocation("Candary (Master Romancer)")
        & Ownable("Candary")
        & Has("Bird of Paradise Seeds"),
        "Chippopotamus (Variant #1)": Has("Mushroom"),
        "Chippopotamus (Variant #2)": Has("Water Lily Seeds"),
        "Chippopotamus (Variant #3)": Has("Blackberry Jam"),
    }

    # This species has no generated award locations.
    choclodocus = {}

    chocstrich = {
        "Chocstrich (Resident)": Has("Sand")
        & Ownable("Cluckles")
        & Has("Cactus Seeds"),
        "Chocstrich (Visit)": CanReachLocation("Chocstrich (Resident)"),
        "Chocstrich (Romance)": Ownable("Raisant") & Ownable("S'morepion"),
        "Chocstrich (Variant #1)": Has("Tiger Lily Seeds"),
        "Chocstrich (Variant #2)": Has("Medicine"),
        "Chocstrich (Variant #3)": Has("Muffins"),
    }

    cinnamonkey = {
        "Cinnamonkey (Visit)": Has("Monkeynut Seeds")
        & Has("Banana Seeds")
        & Has("Barrel"),
        "Cinnamonkey (Romance)": Has("Fez") & Has("Orange Tree Seeds"),
        "Cinnamonkey (Variant #1)": Has("Chili Seeds"),
        "Cinnamonkey (Variant #2)": Has("Blackberry Seeds"),
        "Cinnamonkey (Variant #3)": Has("Water Lily Flower"),
    }

    cluckles = {
        "Cluckles (Visit)": Has("Corn Seeds"),
        "Cluckles (Romance)": Ownable("Whirlm") & Has("Pumpkin Seeds"),
        "Cluckles (Variant #1)": Has("Bluebell Seeds"),
        "Cluckles (Variant #2)": Has("Oak Seeds"),
        "Cluckles (Variant #3)": Has("Medicine"),
    }

    cocoadile = {
        "Sour Cocoadile (Visit)": GardenerLevel(29),
        "Cocoadile (Resident)": CanReachLocation("Sour Cocoadile (Visit)")
        & Has("Ponds")
        & Ownable("Pengum")
        & Ownable("Cherrapin"),
        "Cocoadile (Visit)": Ownable("Cocoadile") & Ownable("Quackberry"),
        "Cocoadile (Romance)": Ownable("Swanana") & Has("Gold Teeth"),
        "Cocoadile (Variant #1)": Has("Bluebell Seeds"),
        "Cocoadile (Variant #2)": Has("Water Lily Seeds"),
        "Cocoadile (Variant #3)": Has("Buttercup Seeds"),
    }

    crowla = {
        "Sour Crowla (Visit)": GardenerLevel(19),
        "Crowla (Resident)": CanReachLocation("Sour Crowla (Visit)")
        & Has("Tombstone")
        & Has("Medicine"),
        "Crowla (Visit)": Ownable("Crowla") & Ownable("Lickatoad") & Has("Birdbath"),
        "Crowla (Romance)": Ownable("Shellybean"),
        "Crowla (Variant #1)": Has("Water Lily Flower"),
        "Crowla (Variant #2)": Has("Bird of Paradise Seeds"),
        "Crowla (Variant #3)": Has("Bluebell Seeds"),
    }

    custacean = {
        "Custacean (Visit)": Has("Sand") & Has("Ponds"),
        "Custacean (Resident)": Has("Surfboard"),
        "Custacean (Romance)": Has("Apple Seeds") & Has("Watercress Seeds"),
        "Custacean (Variant #1)": Has("Orchid Seeds"),
        "Custacean (Variant #2)": Has("Blackberry Jam"),
        "Custacean (Variant #3)": Has("Mushroom"),
    }

    doenut = {
        "Doenut (Visit)": Has("Long Grass")
        & (Has("Blueberry Bush Seeds") | Has("Bluebell Seeds")),
        "Doenut (Romance)": Has("Sunflower Seeds") & Has("Rose Seeds"),
        "Doenut (Variant #1)": Has("Oak Seeds"),
        "Doenut (Variant #2)": Has("Gooseberry Fool"),
        "Doenut (Variant #3)": Has("Corn Seeds"),
    }

    # This species has no generated award locations.
    dragonache = {}

    dragumfly = {
        "Dragumfly (Visit)": GardenerLevel(26) & Ownable("Reddhott") & Has("Ponds"),
        "Dragumfly (Resident)": Has("Bullrush Flower"),
        "Dragumfly (Romance)": Ownable("Raisant")
        & Ownable("Buzzlegum")
        & Has("Snapdragon Seeds"),
        "Dragumfly (Variant #1)": Has("Bluebell Seeds"),
        "Dragumfly (Variant #2)": Has("Pumpkin Seeds"),
        "Dragumfly (Variant #3)": Has("Poison Ivy Seeds"),
    }

    eaglair = {
        "Eaglair (Visit)": Ownable("Elephanilla")
        & Has("Oak Seeds")
        & Has("Species", 5),
        "Eaglair (Resident)": Ownable("Parrybo")
        & Ownable("Cinnamonkey")
        & Has("Species", 10),
        "Eaglair (Romance)": Ownable("Galagoogoo"),
        "Eaglair (Variant #1)": Has("Buttercup Seeds"),
        "Eaglair (Variant #2)": Has("Bluebell Seeds"),
        "Eaglair (Variant #3)": Has("Milk"),
    }

    elephanilla = {
        "Elephanilla (Visit)": Has("Banana Seeds")
        & Has("Chili Seeds")
        & Has("Palm Seeds")
        & Ownable("Salamango"),
        "Elephanilla (Romance)": Has("Gem Seeds")
        & Has("Oak Seeds")
        & Has("Pea Seeds")
        & Has("Ballet Shoes"),
        "Elephanilla (Variant #1)": Has("Bluebell Seeds"),
        "Elephanilla (Variant #2)": Has("Poppy Seeds"),
        "Elephanilla (Variant #3)": Has("Buttercup Seeds"),
    }

    fizzlybear = {
        "Fizzlybear (Visit)": Has("Buzzlegum Home Blueprints")
        & Ownable("Buzzlegum")
        & Ownable("Sweetooth")
        & Has("Prickly Pear Seeds")
        & Has("Honey"),
        "Fizzlybear (Resident)": Ownable("Raisant"),
        "Fizzlybear (Romance)": Ownable("Custacean")
        & Has("Jiggy Earrings")
        & Has("Shark Tooth Necklace")
        & Has("Breegull Carrier"),
        "Fizzlybear (Variant #1)": Has("Watercress Seeds"),
        "Fizzlybear (Variant #2)": Has("Sunflower Seeds"),
        "Fizzlybear (Variant #3)": Has("Carrot Seeds"),
    }

    flapyak = {
        "Flapyak (Visit)": GardenerLevel(15),
        "Flapyak (Resident)": Has("Snow") & Has("Fir Seeds") & Has("Figgy Pudding"),
        "Flapyak (Romance)": Has("Coffee")
        & Has("Gooseberry Seeds")
        & Has("Daisy Hair Flower"),
        "Flapyak (Variant #1)": Has("Blueberry Bush Seeds"),
        "Flapyak (Variant #2)": Has("Chili Seeds"),
        "Flapyak (Variant #3)": Has("Watercress Flower"),
    }

    fourheads = {
        "Fourheads (Resident)": Ownable("Twingersnap")
        & CanReachLocation("Twingersnap (Romance)"),
        "Fourheads (Romance)": Ownable("Lackatoad")
        & Ownable("S'morepion")
        & Has("Hemlock Seeds"),
        "Fourheads (Variant #1)": Has("Bluebell Seeds"),
        "Fourheads (Variant #2)": Has("Honey"),
        "Fourheads (Variant #3)": Has("Medicine"),
    }

    fudgehog = {
        "Fudgehog (Visit)": Has("Holly Bush Seeds") & Has("Thistle Seeds"),
        "Fudgehog (Resident)": Has("Pile of Leaves"),
        "Fudgehog (Romance)": Has("Milk") & Has("Bread"),
        "Fudgehog (Variant #1)": Has("Bluebell Seeds"),
        "Fudgehog (Variant #2)": Has("Poison Ivy Seeds"),
        "Fudgehog (Variant #3)": Has("Chili Seeds"),
    }

    galagoogoo = {
        "Galagoogoo (Visit)": HaveTourOfSour()
        & Has("Moon-on-a-Stick")
        & (Ownable("Mothdrop") | Has("Tulip Seeds")),
        "Galagoogoo (Resident)": Has("Tulip Seeds")
        & Ownable("Mothdrop")
        & Has("Watchlings"),
        "Galagoogoo (Romance)": Has("Orchid Seeds") & Ownable("Chewnicorn"),
        "Galagoogoo (Variant #1)": Has("Bread"),
        "Galagoogoo (Variant #2)": Has("Poison Ivy Seeds"),
        "Galagoogoo (Variant #3)": Has("Sunflower Seeds"),
    }

    geckie = {
        "Geckie (Resident)": Has("Sand") & Ownable("White Flutterscotch"),
        "Geckie (Romance)": Ownable("Mothdrop"),
        "Geckie (Variant #1)": Has("Pumpkin Seeds"),
        "Geckie (Variant #2)": Has("Cactus Seeds"),
        "Geckie (Variant #3)": Has("Fireweed Seeds"),
    }

    goobaa = {
        "Goobaa (Visit)": Has("Snowdrop Seeds")
        & Has("Long Grass")
        & Ownable("Candary"),
        "Goobaa (Resident)": Has("Fences"),
        "Goobaa (Romance)": Has("Thistle Seeds") & Has("Poison Ivy Seeds"),
        "Goobaa (Variant #1)": Has("Bluebell Seeds"),
        "Goobaa (Variant #2)": Has("Tulip Seeds"),
        "Goobaa (Variant #3)": Has("Water Lily Seeds"),
    }

    green_flutterscotch = {
        "Green Flutterscotch (Resident)": Has("Watercress Seeds"),
        "Green Flutterscotch (Romance)": Has("Gooseberry Seeds"),
    }

    hoghurt = {
        "Hoghurt (Resident)": Ownable("Rashberry") & Has("Cheesecake"),
        "Hoghurt (Romance)": Has("Muffins")
        & Has("Big Jolly Lips")
        & Has("Weather-Girl Wig")
        & Has("Pendant Earrings"),
        "Hoghurt (Variant #1)": Has("Buttercup Seeds"),
        "Hoghurt (Variant #2)": Has("Tulip Seeds"),
        "Hoghurt (Variant #3)": Has("Carrot Seeds"),
    }

    hootyfruity = {
        "Hootyfruity (Visit)": Ownable("Mousemallow")
        & Ownable("Sherbat")
        & Has("Mousemallow Home Blueprints")
        & Has("Sherbat Home Blueprints"),
        "Hootyfruity (Romance)": Ownable("Squazzil")
        & Ownable("Lemmoning")
        & Has("Geek Glasses"),
        "Hootyfruity (Variant #1)": Has("Gooseberry Seeds"),
        "Hootyfruity (Variant #2)": Has("Water Lily Seeds"),
        "Hootyfruity (Variant #3)": Has("Carrot Seeds"),
    }

    horstachio = {
        "Horstachio (Visit)": Has("Hay Bale"),
        "Horstachio (Resident)": Has("Apple Seeds") & Has("Carrot Seeds"),
        "Horstachio (Romance)": Has("Toffee Apple")
        & Has("Horseradish")
        & Has("Rosette"),
        "Horstachio (Variant #1)": Has("Watercress Flower"),
        "Horstachio (Variant #2)": Has("Bluebell Seeds"),
        "Horstachio (Variant #3)": Has("Chili Seeds"),
    }

    jameleon = {
        "Jameleon (Visit)": Has("Unique Flutterscotch", 4),
        "Jameleon (Resident)": Has("Unique Flutterscotch", 5),
        "Jameleon (Romance)": Ownable("Taffly") & Has("Red Eye Rainbow"),
        "Jameleon (Variant #1)": Has("Bluebell Seeds"),
        "Jameleon (Variant #2)": Has("Orchid Seeds"),
        "Jameleon (Variant #3)": Has("Carrot Cake"),
    }

    jeli = {
        "Jeli (Visit)": GardenerLevel(31),
        "Jeli (Resident)": Has("Snow") & Has("Banana Split") & Has("Orchid Seeds"),
        "Jeli (Romance)": Has("Figgy Pudding")
        & Has("Arctic Pinata", 1)
        & Has("Snow Shoes"),
        "Jeli (Variant #1)": Has("Medicine"),
        "Jeli (Variant #2)": Has("Sunflower Seeds"),
        "Jeli (Variant #3)": Has("Muffins"),
    }

    juicygoose = {
        "Juicygoose (Resident)": Ownable("Quackberry")
        & Has("Gooseberry Seeds")
        & Has("Snow"),
        "Juicygoose (Visit)": CanReachLocation("Juicygoose (Resident)"),
        "Juicygoose (Romance)": Has("Ponds")
        & Ownable("Newtgat")
        & Has("Fish Fountain"),
        "Juicygoose (Variant #1)": Has("Oak Seeds"),
        "Juicygoose (Variant #2)": Has("Water Lily Seeds"),
        "Juicygoose (Variant #3)": Has("Banana Seeds"),
    }

    kittyfloss = {
        "Kittyfloss (Visit)": Ownable("Mousemallow") & Has("Milk"),
        "Kittyfloss (Resident)": Ownable("Sparrowmint"),
        "Kittyfloss (Romance)": Ownable("Lemmoning") & Ownable("Candary"),
        "Kittyfloss (Variant #1)": Has("Medicine"),
        "Kittyfloss (Variant #2)": Has("Bluebell Seeds"),
        "Kittyfloss (Variant #3)": Has("Water Lily Flower"),
    }

    lackatoad = {
        "Lackatoad (Resident)": Ownable("Lickatoad") & Has("Nightshade Berry Seeds"),
        "Lackatoad (Romance)": Has("Hemlock Seeds")
        & Has("Toadstool Seeds")
        & Has("Ponds"),
        "Lackatoad (Variant #1)": Has("Bluebell Seeds"),
        "Lackatoad (Variant #2)": Has("Banana Seeds"),
        "Lackatoad (Variant #3)": Has("Water Lily Seeds"),
    }

    lemmoning = {
        "Sour Lemmoning (Visit)": GardenerLevel(6),
        "Lemmoning (Resident)": Has("Snow") & Has("Stew") & Has("Horseradish"),
        "Lemmoning (Visit)": Ownable("Lemmoning"),
        "Lemmoning (Romance)": Has("Fir Seeds"),
        "Lemmoning (Variant #1)": Has("Bluebell Seeds"),
        "Lemmoning (Variant #2)": Has("Pea Seeds"),
        "Lemmoning (Variant #3)": Has("Tiger Lily Seeds"),
    }

    lickatoad = {
        "Lickatoad (Visit)": Has("Ponds"),
        "Lickatoad (Resident)": Ownable("Taffly"),
        "Lickatoad (Romance)": Ownable("Green Flutterscotch"),
        "Lickatoad (Variant #1)": Has("Gooseberry Seeds"),
        "Lickatoad (Variant #2)": Has("Apple Seeds"),
        "Lickatoad (Variant #3)": Has("Bluebell Seeds"),
    }

    limeoceros = {
        "Sour Limeoceros (Visit)": GardenerLevel(38),
        "Limeoceros (Resident)": CanReachLocation("Sour Limeoceros (Visit)")
        & Ownable("Parmadillo"),
        "Limeoceros (Visit)": Ownable("Limeoceros") & Has("Thistle Seeds"),
        "Limeoceros (Romance)": Has("Fruity Hat")
        & Has("Bling Earrings")
        & Has("Palm Seeds")
        & Has("Sand"),
        "Limeoceros (Variant #1)": Has("Bluebell Seeds"),
        "Limeoceros (Variant #2)": Has("Cactus Seeds"),
        "Limeoceros (Variant #3)": Has("Cheese"),
    }

    macaraccoon = {
        "Sour Macaraccoon (Visit)": GardenerLevel(28),
        "Macaraccoon (Resident)": Has("Master Romancer Award", 5) & Ownable("Cluckles"),
        "Macaraccoon (Visit)": Ownable("Macaraccoon")
        & (Ownable("Syrupent") | Ownable("Twingersnap") | Ownable("Fourheads")),
        "Macaraccoon (Romance)": Ownable("Arocknid") & Ownable("Geckie"),
        "Macaraccoon (Variant #1)": Has("Bluebell Seeds"),
        "Macaraccoon (Variant #2)": Has("Water Lily Seeds"),
        "Macaraccoon (Variant #3)": Has("Mushroom"),
    }

    mallowolf = {
        "Sour Mallowolf (Visit)": GardenerLevel(32),
        "Mallowolf (Resident)": CanReachLocation("Sour Mallowolf (Visit)")
        & Ownable("Hoghurt"),
        "Mallowolf (Visit)": Ownable("Mallowolf") & Ownable("Rashberry"),
        "Mallowolf (Romance)": Ownable("Goobaa") & Ownable("Juicygoose"),
        "Mallowolf (Variant #1)": Has("Bluebell Seeds"),
        "Mallowolf (Variant #2)": Has("Water Lily Seeds"),
        "Mallowolf (Variant #3)": Has("Blackberry Seeds"),
    }

    moojoo = {
        "Moojoo (Resident)": Has("Fir Seeds") & Ownable("Doenut") & Has("Snow"),
        "Moojoo (Visit)": CanReachLocation("Moojoo (Resident)"),
        "Moojoo (Romance)": Has("Blackberry Jam")
        & Has("Doenut Stalker")
        & Has("Caterpillars"),
        "Moojoo (Variant #1)": Has("Watercress Flower"),
        "Moojoo (Variant #2)": Has("Bluebell Seeds"),
        "Moojoo (Variant #3)": Has("Buttercup Seeds"),
    }

    moozipan = {
        "Moozipan (Visit)": Has("Long Grass")
        & Has("Milk Churn")
        & Has("Buttercup Seeds"),
        "Moozipan (Resident)": Has("Gooseberry Fool"),
        "Moozipan (Romance)": Has("Banana Split") & Has("Dandelion Seeds"),
        "Moozipan (Variant #1)": Has("Sandwich"),
        "Moozipan (Variant #2)": Has("Banana Seeds"),
        "Moozipan (Variant #3)": Has("Snapdragon Seeds"),
    }

    mothdrop = {
        "Mothdrop (Visit)": Has("Firebrand"),
        "Mothdrop (Resident)": Has("Bluebell Seeds"),
        "Mothdrop (Romance)": Has("Hazelnut Seeds"),
        "Mothdrop (Variant #1)": Has("Turnip Seeds"),
        "Mothdrop (Variant #2)": Has("Daisy Seeds"),
        "Mothdrop (Variant #3)": Has("Watercress Flower"),
    }

    mousemallow = {
        "Mousemallow (Visit)": Has("Turnip Seeds"),
        "Mousemallow (Romance)": Has("Yam Seeds"),
        "Mousemallow (Variant #1)": Has("Cheese"),
        "Mousemallow (Variant #2)": Has("Daisy Seeds"),
        "Mousemallow (Variant #3)": Has("Bluebell Seeds"),
    }

    newtgat = {
        "Newtgat (Visit)": Has("Ponds") & Has("Watercress Seeds"),
        "Newtgat (Romance)": Ownable("Raisant"),
        "Newtgat (Variant #1)": Has("Bird of Paradise Seeds"),
        "Newtgat (Variant #2)": Has("Water Lily Seeds"),
        "Newtgat (Variant #3)": Has("Bluebell Seeds"),
    }

    orange_flutterscotch = {
        "Orange Flutterscotch (Resident)": Has("Bird of Paradise Seeds"),
        "Orange Flutterscotch (Romance)": Has("Orange Tree Seeds"),
    }

    parmadillo = {
        "Parmadillo (Resident)": Ownable("Fudgehog") & Has("Palm Seeds"),
        "Parmadillo (Romance)": Has("Orange Tree Seeds") & Has("Sand"),
        "Parmadillo (Variant #1)": Has("Hemlock Seeds"),
        "Parmadillo (Variant #2)": Has("Medicine"),
        "Parmadillo (Variant #3)": Has("Banana Seeds"),
    }

    parrybo = {
        "Parrybo (Visit)": Has("Bird of Paradise Seeds") & Ownable("Mallowolf"),
        "Parrybo (Resident)": Has("Orange Tree Seeds") & Has("Monkeynut Seeds"),
        "Parrybo (Romance)": Has("Banana Seeds")
        & Has("Orchid Seeds")
        & Has("Eyepatch")
        & Has("Pirate Statue"),
        "Parrybo (Variant #1)": Has("Venus Pinata Trap Seeds"),
        "Parrybo (Variant #2)": Has("Cheese"),
        "Parrybo (Variant #3)": Has("Bluebell Seeds"),
    }

    peckanmix = {
        "Peckanmix (Visit)": Ownable("Swanana") & Has("Pea Seeds") & Has("Birdbath"),
        "Peckanmix (Resident)": Ownable("Blue Flutterscotch")
        & Ownable("Green Flutterscotch"),
        "Peckanmix (Romance)": Has("Gem Seeds")
        & Has("Pea Soup")
        & Has("Tiara of Tranquility"),
        "Peckanmix (Variant #1)": Has("Gooseberry Fool"),
        "Peckanmix (Variant #2)": Has("Pumpkin Seeds"),
        "Peckanmix (Variant #3)": Has("Wool"),
    }

    pengum = {
        "Pengum (Visit)": GardenerLevel(2),
        "Pengum (Resident)": Has("Snow") & Has("Ponds") & Ownable("Newtgat"),
        "Pengum (Romance)": Has("Conga's Top Hat")
        & Has("Toff Monocle")
        & Has("Secret Agent Bowtie"),
        "Pengum (Variant #1)": Has("Corn Seeds"),
        "Pengum (Variant #2)": Has("Turnip Seeds"),
        "Pengum (Variant #3)": Has("Poppy Seeds"),
    }

    pieena = {
        "Pieena (Resident)": Ownable("Pretztail") & Has("Bone"),
        "Pieena (Visit)": CanReachLocation("Pieena (Resident)"),
        "Pieena (Romance)": Ownable("Chocstrich") & Has("Sand"),
        "Pieena (Variant #1)": Has("Orange Tree Seeds"),
        "Pieena (Variant #2)": Has("Blueberry Bush Seeds"),
        "Pieena (Variant #3)": Has("Blackberry Seeds"),
    }

    pigxie = {
        "Pigxie (Resident)": CanReachLocation("Rashberry (Romance)")
        & CanReachLocation("Swanana (Romance)")
        & Ownable("Swanana")
        & Ownable("Rashberry")
        & Has("Pigxie Home Blueprints"),
        "Pigxie (Romance)": Has("Bullrush Flower")
        & Has("Oak Seeds")
        & Has("Tap Shoes"),
        "Pigxie (Variant #1)": Has("Bluebell Seeds"),
        "Pigxie (Variant #2)": Has("Poppy Seeds"),
        "Pigxie (Variant #3)": Has("Gooseberry Fool"),
    }

    pink_flutterscotch = {
        "Pink Flutterscotch (Resident)": Has("Water Lily Seeds"),
        "Pink Flutterscotch (Romance)": Has("Radish Seeds"),
    }

    polollybear = {
        "Polollybear (Resident)": Ownable("Fizzlybear")
        & Has("Gem Seeds")
        & Has("Snow"),
        "Polollybear (Visit)": CanReachLocation("Polollybear (Resident)"),
        "Polollybear (Romance)": Ownable("Pengum") & Has("Honey"),
        "Polollybear (Variant #1)": Has("Dandelion Seeds"),
        "Polollybear (Variant #2)": Has("Water Lily Flower"),
        "Polollybear (Variant #3)": Has("Gooseberry Seeds"),
    }

    ponocky = {
        "Ponocky (Visit)": Has("Carrot Seeds")
        & HasGroup("Seeds")
        & Has("Bart the Tinkerer"),
        "Ponocky (Romance)": Has("Tail Bow") & Has("Hay Bale") & Has("Carrot Cake"),
        "Ponocky (Variant #1)": Has("Water Lily Flower"),
        "Ponocky (Variant #2)": Has("Bluebell Seeds"),
        "Ponocky (Variant #3)": Has("Bread"),
    }

    pretztail = {
        "Pretztail (Visit)": Ownable("Tartridge") | Ownable("Bunnycomb"),
        "Pretztail (Romance)": Ownable("Cluckles"),
        "Pretztail (Variant #1)": Has("Water Lily Flower"),
        "Pretztail (Variant #2)": Has("Gooseberry Fool"),
        "Pretztail (Variant #3)": Has("Bluebell Seeds"),
    }

    profitamole = {
        "Sour Profitamole (Visit)": GardenerLevel(16),
        "Profitamole (Resident)": Has("Mushroom") & Ownable("Bispotti"),
        "Profitamole (Visit)": Ownable("Profitamole")
        & Ownable("Arocknid")
        & Ownable("Whirlm"),
        "Profitamole (Romance)": Has("Bottles' Glasses") & Ownable("Sweetle"),
        "Profitamole (Variant #1)": Has("Water Lily Seeds"),
        "Profitamole (Variant #2)": Has("Watercress Flower"),
        "Profitamole (Variant #3)": Has("Nightshade Berry Seeds"),
    }

    pudgeon = {
        "Pudgeon (Visit)": Ownable("Profitamole") & Has("Corn Seeds") & Has("Bread"),
        "Pudgeon (Resident)": Has("Bird and Bear Statue"),
        "Pudgeon (Romance)": Has("Reporter's Camera")
        & Has("Snapdragon Seeds")
        & Has("Pirate Statue"),
        "Pudgeon (Variant #1)": Has("Gooseberry Seeds"),
        "Pudgeon (Variant #2)": Has("Blackberry Jam"),
        "Pudgeon (Variant #3)": Has("Bluebell Seeds"),
    }

    purple_flutterscotch = {
        "Purple Flutterscotch (Resident)": Has("Thistle Seeds"),
        "Purple Flutterscotch (Romance)": Has("Turnip Seeds"),
    }

    quackberry = {
        "Quackberry (Visit)": Has("Ponds") & Has("Corn Seeds"),
        "Quackberry (Resident)": Has("Bread"),
        "Quackberry (Romance)": Ownable("Custacean"),
        "Quackberry (Variant #1)": Has("Bluebell Seeds"),
        "Quackberry (Variant #2)": Has("Bird of Paradise Seeds"),
        "Quackberry (Variant #3)": Has("Water Lily Flower"),
    }

    raisant = {
        "Raisant (Visit)": Has("Buttercup Seeds") & Has("Honey"),
        "Raisant (Romance)": Has("Sandwich"),
        "Raisant (Variant #1)": Has("Sunflower Seeds"),
        "Raisant (Variant #2)": Has("Blackberry Seeds"),
        "Raisant (Variant #3)": Has("Water Lily Flower"),
    }

    rashberry = {
        "Rashberry (Visit)": Has("Gooseberry Seeds") & Has("Chili Seeds"),
        "Rashberry (Romance)": Has("Pea Soup")
        & Has("Muffins")
        & Has("Bling Nose-Ring"),
        "Rashberry (Variant #1)": Has("Poppy Seeds"),
        "Rashberry (Variant #2)": Has("Watercress Seeds"),
        "Rashberry (Variant #3)": Has("Nightshade Berry Seeds"),
    }

    red_flutterscotch = {
        "Red Flutterscotch (Resident)": Has("Poppy Seeds"),
        "Red Flutterscotch (Romance)": Has("Holly Bush Seeds"),
    }

    reddhott = {
        "Reddhott (Resident)": Ownable("Taffly") & Has("Firebrand"),
        "Reddhott (Romance)": Has("Chili Seeds")
        & Has("Radish Seeds")
        & Has("Fireweed Seeds"),
        "Reddhott (Variant #1)": Has("Water Lily Flower"),
        "Reddhott (Variant #2)": Has("Bluebell Seeds"),
        "Reddhott (Variant #3)": Has("Carrot Cake"),
    }

    roario = {
        "Roario (Visit)": GardenerLevel(38) & Ownable("Doenut") & Ownable("Zumbug"),
        "Roario (Romance)": Has("Crown"),
        "Roario (Variant #1)": Has("Bluebell Seeds"),
        "Roario (Variant #2)": Has("Medicine"),
        "Roario (Variant #3)": Has("Sunflower Seeds"),
    }

    robean = {
        "Robean (Resident)": Has("Snow"),
        "Robean (Romance)": Ownable("Bispotti"),
        "Robean (Variant #1)": Has("Fireweed Seeds"),
        "Robean (Variant #2)": Has("Gooseberry Fool"),
        "Robean (Variant #3)": Has("Carrot Seeds"),
    }

    smorepion = {
        "Sour S'morepion (Visit)": GardenerLevel(12),
        "S'morepion (Resident)": Has("Snow") & Ownable("Buzzlegum"),
        "S'morepion (Visit)": Ownable("S'morepion"),
        "S'morepion (Romance)": Has("Nightshade Berry Seeds") & Has("Sand"),
        "S'morepion (Variant #1)": Has("Milk"),
        "S'morepion (Variant #2)": Has("Jack 'o' Lantern"),
        "S'morepion (Variant #3)": Has("Cactus Seeds"),
    }

    salamango = {
        "Salamango (Resident)": Ownable("Newtgat") & Has("Chili Seeds"),
        "Salamango (Romance)": Has("Fireweed Seeds") & Ownable("Reddhott"),
        "Salamango (Variant #1)": Has("Banana Seeds"),
        "Salamango (Variant #2)": Has("Gooseberry Seeds"),
        "Salamango (Variant #3)": Has("Milk"),
    }

    sarsgorilla = {
        "Sarsgorilla (Visit)": Ownable("Bonboon")
        & Has("Long Grass")
        & Has("Monkeynut Seeds"),
        "Sarsgorilla (Resident)": Has("Coconut Macaroons")
        & Has("Banana Seeds")
        & Has("Peanut Butter"),
        "Sarsgorilla (Romance)": Has("Funky Tie") & Has("Bread") & Has("Marmalade"),
        "Sarsgorilla (Variant #1)": Has("Apple Seeds"),
        "Sarsgorilla (Variant #2)": Has("Bone"),
        "Sarsgorilla (Variant #3)": Has("Pea Soup"),
    }

    shellybean = {
        "Sour Shellybean (Visit)": GardenerLevel(7),
        "Shellybean (Resident)": Has("Blackberry Seeds") & Has("Radish Seeds"),
        "Shellybean (Visit)": Ownable("Shellybean") & Has("Thistle Seeds"),
        "Shellybean (Romance)": Has("Garlic Butter"),
        "Shellybean (Variant #1)": Has("Gooseberry Seeds"),
        "Shellybean (Variant #2)": Has("Corn Seeds"),
        "Shellybean (Variant #3)": Has("Bluebell Seeds"),
    }

    sherbat = {
        "Sour Sherbat (Visit)": GardenerLevel(11),
        "Sherbat (Resident)": Has("Garlic Seeds"),
        "Sherbat (Visit)": Ownable("Sherbat") & Ownable("Mothdrop"),
        "Sherbat (Romance)": Has("Tulip Seeds"),
        "Sherbat (Variant #1)": Has("Chili Seeds"),
        "Sherbat (Variant #2)": Has("Sunflower Seeds"),
        "Sherbat (Variant #3)": Has("Bluebell Seeds"),
    }

    smelba = {
        "Sour Smelba (Visit)": GardenerLevel(23),
        "Smelba (Resident)": Has("Rose Seeds"),
        "Smelba (Visit)": Ownable("Smelba") & Has("Garlic Seeds"),
        "Smelba (Romance)": Has("Romantic Flower") & Has("Air Fresheners"),
        "Smelba (Variant #1)": Has("Chili Seeds"),
        "Smelba (Variant #2)": Has("Fireweed Seeds"),
        "Smelba (Variant #3)": Has("Blackberry Jam"),
    }

    sparrowmint = {
        "Sparrowmint (Visit)": Ownable("Whirlm"),
        "Sparrowmint (Romance)": Has("Bluebell Seeds"),
        "Sparrowmint (Variant #1)": Has("Thistle Seeds"),
        "Sparrowmint (Variant #2)": Has("Water Lily Flower"),
        "Sparrowmint (Variant #3)": Has("Watercress Flower"),
    }

    squazzil = {
        "Squazzil (Visit)": Has("Hazelnut Seeds"),
        "Squazzil (Romance)": Has("Sunflower Seeds"),
        "Squazzil (Variant #1)": Has("Water Lily Seeds"),
        "Squazzil (Variant #2)": Has("Watercress Seeds"),
        "Squazzil (Variant #3)": Has("Snapdragon Seeds"),
    }

    swanana = {
        "Swanana (Visit)": GardenerLevel(27) & Has("Weedlings") & Has("Swan Fountain"),
        "Swanana (Resident)": Has("Ponds") & Has("Sandwich"),
        "Swanana (Romance)": Has("Diamond Choker") & Has("Water Lily Seeds"),
        "Swanana (Variant #1)": Has("Medicine"),
        "Swanana (Variant #2)": Has("Gooseberry Seeds"),
        "Swanana (Variant #3)": Has("Snapdragon Seeds"),
    }

    sweetle = {
        "Sweetle (Resident)": Has("Sand"),
        "Sweetle (Romance)": Has("Turnip Seeds"),
        "Sweetle (Variant #1)": Has("Marmalade"),
        "Sweetle (Variant #2)": Has("Snowdrop Seeds"),
        "Sweetle (Variant #3)": Has("Water Lily Seeds"),
    }

    sweetooth = {
        "Sweetooth (Visit)": Has("Ponds") & Has("Fir Seeds"),
        "Sweetooth (Resident)": Has("Water Lily Seeds"),
        "Sweetooth (Romance)": Has("Bullrush Flower"),
        "Sweetooth (Variant #1)": Has("Medicine"),
        "Sweetooth (Variant #2)": Has("Sunflower Seeds"),
        "Sweetooth (Variant #3)": Has("Bluebell Seeds"),
    }

    syrupent = {
        "Syrupent (Visit)": Ownable("Mousemallow"),
        "Syrupent (Romance)": Ownable("Robean"),
        "Syrupent (Variant #1)": Has("Bluebell Seeds"),
        "Syrupent (Variant #2)": Has("Buttercup Seeds"),
        "Syrupent (Variant #3)": Has("Medicine"),
    }

    taffly = {
        "Taffly (Visit)": Has("Daisy Seeds") & HaveFruit(),
        "Taffly (Variant #1)": Has("Poison Ivy Seeds"),
        "Taffly (Variant #2)": Has("Buttercup Seeds"),
        "Taffly (Variant #3)": Has("Blackberry Seeds"),
    }

    tartridge = {
        "Tartridge (Visit)": Has("Daisy Seeds"),
        "Tartridge (Romance)": Ownable("Sweetle"),
        "Tartridge (Variant #1)": Has("Blueberry Bush Seeds"),
        "Tartridge (Variant #2)": Has("Orange Tree Seeds"),
        "Tartridge (Variant #3)": Has("Medicine"),
    }

    tigermisu = {
        "Tigermisu (Visit)": Has("Tiger Lily Seeds") & Ownable("Zumbug"),
        "Tigermisu (Resident)": Ownable("Moojoo") & Ownable("Buzzlegum"),
        "Tigermisu (Romance)": Ownable("Camello")
        & Ownable("Peckanmix")
        & Has("Sabreman Helmet"),
        "Tigermisu (Variant #1)": Has("Banana Split"),
        "Tigermisu (Variant #2)": Has("Horseradish"),
        "Tigermisu (Variant #3)": Has("Water Lily Flower"),
    }

    twingersnap = {
        "Twingersnap (Resident)": Ownable("Syrupent")
        & CanReachLocation("Syrupent (Romance)"),
        "Twingersnap (Romance)": Ownable("Squazzil") & Ownable("Tartridge"),
        "Twingersnap (Variant #1)": Has("Snapdragon Seeds"),
        "Twingersnap (Variant #2)": Has("Venus Pinata Trap Seeds"),
        "Twingersnap (Variant #3)": Has("Medicine"),
    }

    vulchurro = {
        "Vulchurro (Visit)": GardenerLevel(12),
        "Vulchurro (Resident)": Has("Sand") & Has("Bone") & Ownable("Crowla"),
        "Vulchurro (Romance)": Has("Jelly") & Has("Cactus Seeds"),
        "Vulchurro (Variant #1)": Has("Water Lily Flower"),
        "Vulchurro (Variant #2)": Has("Bluebell Seeds"),
        "Vulchurro (Variant #3)": Has("Pea Seeds"),
    }

    walrusk = {
        "Walrusk (Visit)": Has("Snow") & Has("Ponds") & Has("Bullrush Flower"),
        "Walrusk (Resident)": Ownable("Custacean"),
        "Walrusk (Romance)": Has("Radish Seeds")
        & Has("Watercress Seeds")
        & Has("Bushy Moustache"),
        "Walrusk (Variant #1)": Has("Pea Seeds"),
        "Walrusk (Variant #2)": Has("Snapdragon Seeds"),
        "Walrusk (Variant #3)": Has("Medicine"),
    }

    whirlm = {
        "Whirlm (Variant #1)": Has("Turnip Seeds"),
        "Whirlm (Variant #2)": Has("Water Lily Seeds"),
        "Whirlm (Variant #3)": Has("Watercress Seeds"),
    }

    white_flutterscotch = {
        "White Flutterscotch (Visit)": Has("Daisy Seeds"),
        "White Flutterscotch (Romance)": Has("Snowdrop Seeds"),
    }

    yellow_flutterscotch = {
        "Yellow Flutterscotch (Resident)": Has("Buttercup Seeds"),
        "Yellow Flutterscotch (Romance)": Has("Corn Seeds"),
    }

    zumbug = {
        "Zumbug (Resident)": Ownable("Horstachio")
        & (Has("Blackberry Seeds") & Has("Daisy Seeds")),
        "Zumbug (Romance)": Has("Long Grass")
        & Has("Orchid Seeds")
        & Has("Blackberry Jam"),
        "Zumbug (Variant #1)": Has("Bluebell Seeds"),
        "Zumbug (Variant #2)": Has("Carrot Cake"),
        "Zumbug (Variant #3)": Has("Water Lily Seeds"),
    }

    species_rulesets = (
        arocknid,
        badgesicle,
        barkbark,
        bispotti,
        black_flutterscotch,
        blue_flutterscotch,
        bonboon,
        brown_flutterscotch,
        bunnycomb,
        buzzenge,
        buzzlegum,
        camello,
        candary,
        cherrapin,
        chewnicorn,
        chippopotamus,
        choclodocus,
        chocstrich,
        cinnamonkey,
        cluckles,
        cocoadile,
        crowla,
        custacean,
        doenut,
        dragonache,
        dragumfly,
        eaglair,
        elephanilla,
        fizzlybear,
        flapyak,
        fourheads,
        fudgehog,
        galagoogoo,
        geckie,
        goobaa,
        green_flutterscotch,
        hoghurt,
        hootyfruity,
        horstachio,
        jameleon,
        jeli,
        juicygoose,
        kittyfloss,
        lackatoad,
        lemmoning,
        lickatoad,
        limeoceros,
        macaraccoon,
        mallowolf,
        moojoo,
        moozipan,
        mothdrop,
        mousemallow,
        newtgat,
        orange_flutterscotch,
        parmadillo,
        parrybo,
        peckanmix,
        pengum,
        pieena,
        pigxie,
        pink_flutterscotch,
        polollybear,
        ponocky,
        pretztail,
        profitamole,
        pudgeon,
        purple_flutterscotch,
        quackberry,
        raisant,
        rashberry,
        red_flutterscotch,
        reddhott,
        roario,
        robean,
        smorepion,
        salamango,
        sarsgorilla,
        shellybean,
        sherbat,
        smelba,
        sparrowmint,
        squazzil,
        swanana,
        sweetle,
        sweetooth,
        syrupent,
        taffly,
        tartridge,
        tigermisu,
        twingersnap,
        vulchurro,
        walrusk,
        whirlm,
        white_flutterscotch,
        yellow_flutterscotch,
        zumbug,
    )

    # Only register rules after their placeholders have been filled in.
    rules = merge_rules(
        *(
            {location: rule for location, rule in ruleset.items() if rule is not None}
            for ruleset in species_rulesets
        )
    )

    # Finally, apply all universal rules that affect every Pinata
    return merge_rules(
        rules,
        get_universal_pinata_rules(world),
    )


def get_universal_pinata_rules(world):
    """Returns requirements that affect all Pinatas."""

    rules = {}

    locations = {location.name for location in world.get_locations()}

    evolved_species_with_trap_visit_awards = {
        "Chocstrich",
        "Moojoo",
        "Pieena",
        "Juicygoose",
        "Polollybear",
    }

    for pinata in sorted(pinata_names):

        visit = f"{pinata} (Visit)"
        resident = f"{pinata} (Resident)"
        romance = f"{pinata} (Romance)"
        master = f"{pinata} (Master Romancer)"
        party = f"{pinata} (Sent to Party)"

        # Master Romancer requires Romance
        if master in locations and romance in locations:
            rules[master] = CanReachLocation(romance)

        # Residency requires a Visit (except for evolved species you can catch in subgardens and sours)
        if (
            resident in locations
            and visit in locations
            and pinata not in sour_species
            and pinata not in evolved_species_with_trap_visit_awards
        ):
            rules[resident] = CanReachLocation(visit)

        # Romance requires ownership and Home Blueprints
        if romance in locations and resident in locations:
            rules[romance] = Ownable(pinata) & Has(get_home_blueprint_name(pinata))

        # Flutterscotch variants require White Flutterscotch
        if "Flutterscotch" in pinata and pinata != "White Flutterscotch":
            append_rule(rules, resident, Ownable("White Flutterscotch"))

        # Variants require ownership
        for variant in range(1, 4):
            variant_location = f"{pinata} (Variant #{variant})"

            if variant_location in locations and resident in locations:
                rules[variant_location] = Ownable(pinata)

        # Sour Pinata taming require the corresponding Sour Visit location to be reachable
        if pinata in sour_species:
            append_rule(
                rules,
                resident,
                CanReachLocation(f"Sour {pinata} (Visit)"),
            )

        # Party requires Residency and Candy
        # TODO: Eventually we could factor in other ways to make Pinatas happy...
        if party in locations and resident in locations:
            rules[party] = CanReachLocation(resident) & (
                Has("Joy Candy") | Has("Happy Candy")
            )

    return rules
